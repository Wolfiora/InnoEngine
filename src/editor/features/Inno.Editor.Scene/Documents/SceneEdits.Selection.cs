using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Deletes selected subtrees in one History entry.
    /// </summary>
    /// <param name="targets">
    /// Distinct object snapshots; every owner is validated before the first mutation.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The deletion outcome. An unavailable or stale target prevents every deletion.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. A paused Play selection must contain nonoverlapping roots in one scene.
    /// In Edit Mode, descendants covered by a selected ancestor are omitted.
    /// </remarks>
    public ValueTask<SceneEditResult> DeleteGameObjectsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.Deletion(targets), cancellationToken);

    internal SceneEditResult? CheckDeleteGameObjects(IReadOnlyList<SceneObjectSnapshot> targets)
    {
        if (targets.Count == 0)
        {
            return new(SceneEditStatus.Rejected, "Select at least one object to delete.");
        }
        if (PlayOwnerFor(targets[0].reference) is { } remote)
        {
            return CheckPlaySubtree(remote, targets);
        }
        var seen = new HashSet<EditorObjectReference>();
        foreach (SceneObjectSnapshot target in targets)
        {
            if (target.kind != SceneObjectKind.Object || !seen.Add(target.reference))
            {
                return new(SceneEditStatus.Rejected, "Select distinct game objects to delete.");
            }
            if (CheckAuthoringStructure(target) is { } failure)
            {
                return failure;
            }
        }
        return null;
    }

    private ValueTask<SceneEditResult> ApplyDeletionAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        if (CheckDeleteGameObjects(targets) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        const string HISTORY_NAME = "Delete GameObjects";
        if (PlayOwnerFor(targets[0].reference) is { } remote)
        {
            return SubmitPlaySubtreeAsync(
                remote,
                targets,
                ScriptExecutionSceneEditOperation.RemoveSubtree,
                HISTORY_NAME,
                cancellationToken
            );
        }
        SceneWorld world = m_workspace.world;
        GameObject[] unique = targets.Select(target => ResolveLocalTarget<GameObject>(world, target.reference)).ToArray();
        HashSet<Guid> selected = unique.Select(value => value.identity.persistentID).ToHashSet();
        GameObject[] roots = unique.Where(value => !HasSelectedAncestor(value, selected)).ToArray();
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(HISTORY_NAME);
        foreach (GameObject target in roots)
        {
            if (!DeleteLocalGameObject(target))
            {
                return ValueTask.FromResult(
                    new SceneEditResult(SceneEditStatus.TargetUnavailable, "A selected object retired during deletion.")
                );
            }
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied));
    }

    private SceneEditResult? CheckPlaySubtree(
        PlaySceneProjection remote,
        IReadOnlyList<SceneObjectSnapshot> targets
    ) {
        if (targets.Count is 0 or > ScriptExecutionSceneEdit.TARGET_LIMIT)
        {
            return new(SceneEditStatus.Rejected, "Select a bounded, nonempty group of Play objects.");
        }
        EditorObjectReference scene = targets[0].scene;
        var seen = new HashSet<EditorObjectReference>();
        foreach (SceneObjectSnapshot source in targets)
        {
            if (source.kind != SceneObjectKind.Object || source.siblingIndex is null || !seen.Add(source.reference))
            {
                return new(SceneEditStatus.Rejected, "Select distinct Play game objects.");
            }
            if (remote.Find(source.reference) is not { kind: SceneObjectKind.Object } current)
            {
                return new(SceneEditStatus.TargetUnavailable, "An exact Play object has retired.");
            }
            if (!current.isEditable || source.scene != scene)
            {
                return new(SceneEditStatus.Rejected, "Select editable Play objects from one scene.");
            }
            if (current.scene != source.scene || current.hierarchyRevision != source.hierarchyRevision
                || current.parent != source.parent || current.siblingIndex != source.siblingIndex
            ) {
                return HierarchyConflict();
            }
        }
        foreach (SceneObjectSnapshot source in targets)
        {
            for (EditorObjectReference? parent = source.parent; parent is { } owner && owner != scene;
                 parent = remote.Find(owner)?.parent
            ) {
                if (seen.Contains(owner))
                {
                    return new(SceneEditStatus.Rejected, "Select nonoverlapping Play subtrees.");
                }
            }
        }
        return CheckOwnerAdmission(targets[0].reference);
    }

    private ValueTask<SceneEditResult> SubmitPlaySubtreeAsync(
        PlaySceneProjection remote,
        IReadOnlyList<SceneObjectSnapshot> targets,
        ScriptExecutionSceneEditOperation operation,
        string historyName,
        CancellationToken cancellationToken
    ) {
        SceneObjectSnapshot first = targets[0];
        ScriptExecutionSceneTarget scene = ToWorkerTarget(first.scene);
        ImmutableArray<ScriptExecutionScenePlacement> sourcePlacements = targets.Select(source => new ScriptExecutionScenePlacement(
            scene,
            source.parent is { } parent && parent != source.scene ? ToWorkerTarget(parent) : null,
            source.siblingIndex!.Value
        )).ToImmutableArray();
        bool duplicate = operation == ScriptExecutionSceneEditOperation.DuplicateSubtree;
        ImmutableArray<ScriptExecutionScenePlacement> placements = duplicate
            ? sourcePlacements.Select(source => source with
            {
                index = source.index + 1 + sourcePlacements.Count(other => other.parent == source.parent && other.index < source.index)
            }).ToImmutableArray()
            : sourcePlacements;
        long sequence = remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            operation,
            targets.Select(static source => ToWorkerTarget(source.reference)).ToImmutableArray(),
            [new ScriptExecutionSceneRevision(scene, first.hierarchyRevision)],
            destination: scene,
            subtreePlacements: placements,
            sourcePlacements: duplicate ? sourcePlacements : default
        );
        return SubmitPlayEditAsync(remote, request, historyName, cancellationToken);
    }

    private bool MoveLocalGameObjects(
        IReadOnlyList<EditorObjectReference> targets,
        EditorObjectReference destination,
        EditorObjectReference? parent,
        int insertionIndex
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        using IDisposable scope = m_workspace.EnterSceneExecutionScope();
        SceneWorld world = m_workspace.world;
        m_workspace.EnsureEditable(ResolveLocalTarget<GameScene>(world, destination));
        foreach (EditorObjectReference target in targets)
        {
            m_workspace.EnsureEditable(ResolveLocalTarget<GameObject>(world, target).scene);
        }
        if (parent is EditorObjectReference parentReference)
        {
            _ = ResolveLocalTarget<GameObject>(world, parentReference);
        }
        IReadOnlyList<SceneObjectPlacementChange> changes = world.MoveGameObjects(
            targets.Select(static target => target.runtimeIdentity).ToArray(),
            destination.runtimeIdentity,
            parent?.runtimeIdentity,
            insertionIndex
        );
        if (changes.Count == 0)
        {
            return false;
        }
        SceneObjectPlacement[] before = changes.Select(static change => change.before).ToArray();
        SceneObjectPlacement[] after = changes.Select(static change => change.after).ToArray();
        var data = new SceneHierarchyHistoryData(before, after, before[0].objectID);
        RecordWithRollback(
            () => Record("Move GameObjects", SceneHistoryKinds.HIERARCHY, data.Encode()),
            () => RestorePlacements(before)
        );
        return true;
    }

    private static void ValidateComponent(
        Type type,
        string componentName
    ) {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(Quaternion) && componentName is "euler.x" or "euler.y" or "euler.z")
        {
            return;
        }
        FieldInfo? field = type.GetField(componentName, BindingFlags.Instance | BindingFlags.Public);
        if (!type.IsValueType || field is null || field.IsInitOnly || !field.FieldType.IsPrimitive)
        {
            throw new ArgumentException("A batch component must be a writable public scalar value field.", nameof(componentName));
        }
    }

    private static object CopyComponent(
        object primary,
        object current,
        string componentName
    ) {
        if (primary is Quaternion edited && current is Quaternion existing && componentName.StartsWith("euler.", StringComparison.Ordinal))
        {
            Vector3 next = edited.ToEulerAnglesXYZDegrees();
            Vector3 value = existing.ToEulerAnglesXYZDegrees();
            switch (componentName)
            {
                case "euler.x":
                    value.x = next.x;
                    break;
                case "euler.y":
                    value.y = next.y;
                    break;
                case "euler.z":
                    value.z = next.z;
                    break;
            }
            return Quaternion.FromEulerAnglesXYZDegrees(value).normalized;
        }
        // Only the current public value is boxed and edited; no private state or plugin metadata is retained.
        FieldInfo field = primary.GetType().GetField(componentName, BindingFlags.Instance | BindingFlags.Public)!;
        field.SetValue(current, field.GetValue(primary));
        return current;
    }

    private static bool HasSelectedAncestor(
        GameObject target,
        ISet<Guid> selected
    ) {
        for (Transform? parent = target.transform.parent; parent is not null; parent = parent.parent)
        {
            if (selected.Contains(parent.gameObject.identity.persistentID))
            {
                return true;
            }
        }
        return false;
    }
}
