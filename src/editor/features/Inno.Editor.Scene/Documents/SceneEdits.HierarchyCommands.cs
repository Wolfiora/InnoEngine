using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Moves selected roots in their supplied order. Descendants of selected objects stay with their parents.
    /// </summary>
    /// <param name="targets">
    /// The selected object snapshots from the same world as the destination.
    /// </param>
    /// <param name="destination">
    /// The captured scene or object relative to which objects will be moved.
    /// </param>
    /// <param name="placement">
    /// Whether to place the objects inside, before, or after the destination.
    /// </param>
    /// <param name="index">
    /// For inside placement, the index after removing the moving roots. Null appends.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission; an admitted worker request is drained.
    /// </param>
    /// <returns>
    /// The addressed world's outcome. Retired snapshots are not rebound.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play applies the change between simulation steps.
    /// </remarks>
    public ValueTask<SceneEditResult> MoveGameObjectsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectSnapshot destination,
        ScenePlacement placement,
        int? index = null,
        CancellationToken cancellationToken = default
    ) {
        var batch = new SceneEditBatch(destination);
        batch.MoveGameObjects(targets, placement, index);
        return SubmitAsync(batch, cancellationToken);
    }

    /// <summary>
    /// Renames the exact captured scene if the captured name still matches.
    /// </summary>
    /// <param name="target">
    /// A scene snapshot from the addressed world.
    /// </param>
    /// <param name="name">
    /// The non-blank new display name.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission; an admitted worker request is drained.
    /// </param>
    /// <returns>
    /// The authoritative outcome, including a conflict if the name changed.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play applies the change between simulation steps.
    /// </remarks>
    public ValueTask<SceneEditResult> RenameSceneAsync(
        SceneObjectSnapshot target,
        string name,
        CancellationToken cancellationToken = default
    ) => RenameAsync(target, SceneObjectKind.Scene, name, cancellationToken);

    /// <summary>
    /// Renames the exact captured object if the captured name still matches.
    /// </summary>
    /// <param name="target">
    /// An object snapshot from the addressed world.
    /// </param>
    /// <param name="name">
    /// The non-blank new display name.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission; an admitted worker request is drained.
    /// </param>
    /// <returns>
    /// The authoritative outcome, including a conflict if the name changed.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play applies the change between simulation steps.
    /// </remarks>
    public ValueTask<SceneEditResult> RenameGameObjectAsync(
        SceneObjectSnapshot target,
        string name,
        CancellationToken cancellationToken = default
    ) => RenameAsync(target, SceneObjectKind.Object, name, cancellationToken);

    internal SceneEditResult? CheckMove(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectSnapshot destination,
        ScenePlacement placement,
        int? index
    ) {
        var batch = new SceneEditBatch(destination);
        batch.MoveGameObjects(targets, placement, index);
        return Query(batch).refusal;
    }

    internal SceneEditResult? CheckRename(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        string name
    ) {
        ArgumentNullException.ThrowIfNull(target);
        return target.kind != kind
               ? new SceneEditResult(SceneEditStatus.TargetUnavailable, "The rename target has the wrong kind.")
               : CheckMetadata([new SceneMetadataAssignment(target, name: name)]);
    }

    private PlaySceneProjection? PlayOwnerFor(EditorObjectReference reference)
        => m_workspace.playHierarchy is { } remote && remote.domain == reference.runtimeIdentity.domainID ? remote : null;

    private SceneEditResult? CheckOwnerAdmission(
        EditorObjectReference reference,
        bool property = false
    ) {
        if (PlayOwnerFor(reference) is not { } remote)
        {
            return null;
        }
        if (!m_interactions.history.canRecordIndependentChange)
        {
            return new SceneEditResult(SceneEditStatus.Rejected, "Wait for the pending history operation to finish.");
        }
        if (property)
        {
            return remote.session.canSubmitPropertyEdit
                   ? null
                   : new SceneEditResult(SceneEditStatus.Rejected, "Wait for the property owner.");
        }
        return remote.session.canSubmitSceneEdit
               ? null
               : new SceneEditResult(SceneEditStatus.Rejected, "Wait for the pending Play operation to finish.");
    }

    private ValueTask<SceneEditResult> ApplyMoveAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectSnapshot destination,
        HierarchyMove move,
        CancellationToken cancellationToken
    ) {
        EditorObjectReference[] references = targets.Select(static target => target.reference).ToArray();
        if (PlayOwnerFor(destination.reference) is not { } remote)
        {
            bool applied = MoveLocalGameObjects(
                references,
                move.scene.reference,
                move.parent?.reference,
                move.index ?? int.MaxValue
            );
            return ValueTask.FromResult(new SceneEditResult(applied ? SceneEditStatus.Applied : SceneEditStatus.NoChange));
        }

        ImmutableArray<ScriptExecutionSceneRevision> revisions = targets.Append(move.scene)
            .Select(static target => new ScriptExecutionSceneRevision(ToWorkerTarget(target.scene), target.hierarchyRevision))
            .Distinct()
            .ToImmutableArray();
        long sequence = remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            ScriptExecutionSceneEditOperation.Move,
            references.Select(ToWorkerTarget).ToImmutableArray(),
            revisions,
            ToWorkerTarget(move.scene.reference),
            move.parent is null ? null : ToWorkerTarget(move.parent.reference),
            move.index
        );
        return SubmitPlayEditAsync(remote, request, "Move GameObjects", cancellationToken);
    }

    private SceneEditResult? PrepareMove(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectSnapshot destination,
        ScenePlacement placement,
        int? index,
        out HierarchyMove? move
    ) {
        move = null;
        if (targets.Count is 0 or > ScriptExecutionSceneEdit.TARGET_LIMIT)
        {
            return new(SceneEditStatus.Rejected, "Select a supported number of objects to move.");
        }
        if (m_queries.FindHierarchyTarget(destination.reference) is not { } current
            || m_queries.FindHierarchyTarget(current.scene) is not { } scene
        ) {
            return new(SceneEditStatus.TargetUnavailable, "The move destination has retired.");
        }
        if (current.scene != destination.scene || scene.hierarchyRevision != destination.hierarchyRevision)
        {
            return HierarchyConflict();
        }
        if (current.kind is not (SceneObjectKind.Object or SceneObjectKind.Scene) || !current.isEditable || !scene.isEditable)
        {
            return new(SceneEditStatus.Rejected, "The move destination is read-only.");
        }

        var selected = new HashSet<EditorObjectReference>();
        foreach (SceneObjectSnapshot target in targets)
        {
            if (target is null || m_queries.FindHierarchyTarget(target.reference) is not { kind: SceneObjectKind.Object } source)
            {
                return new(SceneEditStatus.TargetUnavailable, "A move target has retired or is not an object.");
            }
            if (target.scene != source.scene || target.hierarchyRevision != source.hierarchyRevision)
            {
                return HierarchyConflict();
            }
            if (!source.isEditable || !selected.Add(target.reference)
                || target.reference.runtimeIdentity.domainID != destination.reference.runtimeIdentity.domainID
            ) {
                return new(SceneEditStatus.Rejected, "Select distinct editable objects from the destination world.");
            }
        }

        SceneObjectSnapshot? parent;
        switch (placement)
        {
            case ScenePlacement.Inside when index is not < 0:
                parent = current.kind == SceneObjectKind.Object ? current : null;
                break;
            case ScenePlacement.Before or ScenePlacement.After when index is null
            && current.siblingIndex is int sibling && !selected.Contains(current.reference):
                parent = current.parent is { } owner && owner != scene.reference ? m_queries.FindHierarchyTarget(owner) : null;
                if (current.parent != (parent?.reference ?? scene.reference))
                {
                    return new(SceneEditStatus.TargetUnavailable, "The destination parent has retired.");
                }
                int removed = targets.Count(
                    source => (
                        source.scene == scene.reference && source.parent == current.parent && source.siblingIndex < sibling
                    )
                );
                index = sibling - removed + (placement == ScenePlacement.After ? 1 : 0);
                break;
            default:
                return new(SceneEditStatus.Rejected, "The placement is not valid for the destination.");
        }
        for (SceneObjectSnapshot? ancestor = parent; ancestor is { kind: SceneObjectKind.Object };
             ancestor = ancestor.parent is { } owner ? m_queries.FindHierarchyTarget(owner) : null
        ) {
            if (selected.Contains(ancestor.reference))
            {
                return new(SceneEditStatus.Rejected, "A selection cannot be moved beneath itself.");
            }
        }

        move = new(scene, parent, index);
        return CheckOwnerAdmission(destination.reference);
    }

    private ValueTask<SceneEditResult> RenameAsync(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        string name,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(target);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (target.kind != kind)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "The rename target has the wrong kind."));
        }
        return SubmitMetadataAsync(
            [new SceneMetadataAssignment(target, name: name)],
            kind == SceneObjectKind.Scene ? "Rename Scene" : "Rename GameObject",
            cancellationToken
        );
    }

    private static SceneEditResult ToEditResult(ScriptExecutionSceneEditReceipt receipt)
        => receipt.state switch
    {
        ScriptExecutionSceneEditState.Applied => new SceneEditResult(SceneEditStatus.Applied, requestID: receipt.requestID),
        ScriptExecutionSceneEditState.NoChange => new SceneEditResult(SceneEditStatus.NoChange, requestID: receipt.requestID),
        ScriptExecutionSceneEditState.Conflict => new SceneEditResult(
            SceneEditStatus.Conflict,
            "The scene edit preconditions no longer match the worker's state.",
            receipt.requestID
        ),
        ScriptExecutionSceneEditState.TargetUnavailable => new SceneEditResult(
            SceneEditStatus.TargetUnavailable,
            "A worker-owned target has retired.",
            receipt.requestID
        ),
        ScriptExecutionSceneEditState.Rejected => new SceneEditResult(
            SceneEditStatus.Rejected,
            "The worker did not admit the edit.",
            receipt.requestID
        ),
        ScriptExecutionSceneEditState.Canceled => Canceled() with { requestID = receipt.requestID },
        ScriptExecutionSceneEditState.OutcomeUnknown => new SceneEditResult(
            SceneEditStatus.OutcomeUnknown,
            $"The worker could not confirm scene edit {receipt.requestID:D}.",
            receipt.requestID
        ),
        _ => new SceneEditResult(SceneEditStatus.Fault, "The worker failed to execute the edit.", receipt.requestID)
    };

    private static ScriptExecutionSceneTarget ToWorkerTarget(EditorObjectReference reference)
        => new(reference.persistentID, reference.runtimeIdentity.runtimeID);

    private static SceneEditResult HierarchyConflict()
        => new(SceneEditStatus.Conflict, "The target state changed. Read it again.");

    private static SceneEditResult Canceled()
        => new(SceneEditStatus.Canceled, "The edit was canceled before admission.");

    private sealed record HierarchyMove(
        SceneObjectSnapshot scene,
        SceneObjectSnapshot? parent,
        int? index
    );
}
