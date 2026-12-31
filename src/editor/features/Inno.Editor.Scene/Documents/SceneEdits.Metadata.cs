using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Replaces built-in metadata across exact targets owned by one Scene world.
    /// </summary>
    /// <param name="assignments">
    /// One assignment per distinct scene or object.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission; the owner finishes an admitted edit.
    /// </param>
    /// <returns>
    /// The authoritative outcome. An applied batch records one History entry.
    /// </returns>
    /// <remarks>
    /// Call on the Editor owner thread. Only names can be assigned on scenes. Play applies the change between simulation steps.
    /// </remarks>
    public ValueTask<SceneEditResult> SetMetadataAsync(
        IReadOnlyList<SceneMetadataAssignment> assignments,
        CancellationToken cancellationToken = default
    ) => SubmitMetadataAsync(assignments, "Set Scene Metadata", cancellationToken);

    /// <summary>
    /// Assigns an object's tag if its captured tag is still current.
    /// </summary>
    /// <param name="target">
    /// The exact object snapshot returned by SceneQueries.
    /// </param>
    /// <param name="tag">
    /// The nonblank tag, trimmed before assignment.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The owner outcome; an identical tag does not record History.
    /// </returns>
    public ValueTask<SceneEditResult> SetGameObjectTagAsync(
        SceneObjectSnapshot target,
        string tag,
        CancellationToken cancellationToken = default
    ) => SetGameObjectTagsAsync([target], tag, cancellationToken);

    /// <summary>
    /// Assigns an object's layer if its captured layer is still current.
    /// </summary>
    /// <param name="target">
    /// The exact object snapshot returned by SceneQueries.
    /// </param>
    /// <param name="layer">
    /// The project layer slot to assign.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The owner outcome; an identical layer does not record History.
    /// </returns>
    public ValueTask<SceneEditResult> SetGameObjectLayerAsync(
        SceneObjectSnapshot target,
        GameLayer layer,
        CancellationToken cancellationToken = default
    ) => SetGameObjectLayersAsync([target], layer.index, cancellationToken);

    internal SceneEditResult? CheckGameObjectTags(
        IReadOnlyList<SceneObjectSnapshot> targets,
        string tag
    ) => string.IsNullOrWhiteSpace(tag)
         ? new SceneEditResult(SceneEditStatus.Rejected, "The tag must not be blank.")
         : CheckMetadata(targets.Select(target => new SceneMetadataAssignment(target, tag: tag)).ToArray());

    internal SceneEditResult? CheckGameObjectLayers(
        IReadOnlyList<SceneObjectSnapshot> targets,
        int index
    ) => (uint)index >= GameLayer.MAX_COUNT
         ? new SceneEditResult(SceneEditStatus.Rejected, "The layer index is out of range.")
         : CheckMetadata(targets.Select(target => new SceneMetadataAssignment(target, layer: new GameLayer(index))).ToArray());

    internal ValueTask<SceneEditResult> SetGameObjectTagsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        string tag,
        CancellationToken cancellationToken
    ) => SubmitMetadataAsync(
        targets.Select(target => new SceneMetadataAssignment(target, tag: tag)).ToArray(),
        "Set GameObject Tag",
        cancellationToken
    );

    internal ValueTask<SceneEditResult> SetGameObjectLayersAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        int index,
        CancellationToken cancellationToken
    ) => (uint)index >= GameLayer.MAX_COUNT
         ? ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "The layer index is out of range."))
         : SubmitMetadataAsync(
             targets.Select(target => new SceneMetadataAssignment(target, layer: new GameLayer(index))).ToArray(),
             "Set GameObject Layer",
             cancellationToken
         );

    private SceneEditResult? CheckMetadata(IReadOnlyList<SceneMetadataAssignment> assignments)
    {
        if (assignments.Count is 0 or > ScriptExecutionSceneEdit.TARGET_LIMIT)
        {
            return new(SceneEditStatus.Rejected, "Select a supported number of metadata targets.");
        }
        var seen = new HashSet<EditorObjectReference>();
        EditorObjectReference first = assignments[0].target.reference;
        PlaySceneProjection? remote = PlayOwnerFor(first);
        foreach (SceneMetadataAssignment assignment in assignments)
        {
            SceneObjectSnapshot target = assignment.target;
            if (target.kind is not (SceneObjectKind.Scene or SceneObjectKind.Object)
                || target.kind == SceneObjectKind.Scene && (assignment.tag is not null || assignment.layer.HasValue)
                || assignment.active.HasValue && (target.kind != SceneObjectKind.Object || !target.isEnabled.HasValue)
                || assignment.name is null && assignment.tag is null && !assignment.layer.HasValue
                || assignment.name is { } name && string.IsNullOrWhiteSpace(name)
                || assignment.tag is { } tag && string.IsNullOrWhiteSpace(tag)
                || !seen.Add(target.reference) || target.reference.runtimeIdentity.domainID != first.runtimeIdentity.domainID
            ) {
                return new(SceneEditStatus.Rejected, "Use distinct targets from one world and valid metadata fields for each target.");
            }
            if (m_queries.FindHierarchyTarget(target.reference) is not { } current || current.kind != target.kind)
            {
                return new(SceneEditStatus.TargetUnavailable, "A metadata target has retired.");
            }
            if (!current.isEditable)
            {
                return new(SceneEditStatus.Rejected, "Select editable scenes or objects.");
            }
            if (remote is null && (!m_workspace.canPersist
                                   || m_workspace.localWorld?.FindCommitted<EngineObject>(target.reference.runtimeIdentity) is null)
            ) {
                return new(SceneEditStatus.Rejected, "Select a target from the editable authoring world.");
            }
            if (assignment.name is not null && target.name != current.name
                || assignment.tag is not null && target.tag != current.tag
                || assignment.layer.HasValue && target.layerIndex != current.layerIndex
                || assignment.active.HasValue && target.isEnabled != current.isEnabled
            ) {
                return new(SceneEditStatus.Conflict, "The captured metadata has changed. Read it again.");
            }
            if (remote is not null && !CaptureMetadataChange(assignment).isValid)
            {
                return new(SceneEditStatus.Rejected, "The assignment exceeds the Play metadata limits.");
            }
        }
        return CheckOwnerAdmission(first);
    }

    private ValueTask<SceneEditResult> SubmitMetadataAsync(
        IReadOnlyList<SceneMetadataAssignment> assignments,
        string historyName,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.Metadata(assignments, historyName), cancellationToken);

    private ValueTask<SceneEditResult> ApplyMetadataAsync(
        IReadOnlyList<SceneMetadataAssignment> assignments,
        string historyName,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(assignments);
        if (CheckMetadata(assignments) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        if (PlayOwnerFor(assignments[0].target.reference) is { } remote)
        {
            long sequence = remote.NextEditSequence();
            var request = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(sequence),
                sequence,
                ScriptExecutionSceneEditOperation.SetMetadata,
                [],
                [],
                metadata: assignments.Select(static assignment => new ScriptExecutionSceneMetadataEdit(
                    ToWorkerTarget(assignment.target.reference),
                    CaptureMetadataChange(assignment)
                )).ToImmutableArray()
            );
            return SubmitPlayEditAsync(remote, request, historyName, cancellationToken);
        }
        return ValueTask.FromResult(ApplyLocalMetadata(assignments, historyName));
    }

    private SceneEditResult ApplyLocalMetadata(
        IReadOnlyList<SceneMetadataAssignment> assignments,
        string historyName
    ) {
        bool changed = false;
        SceneWorld world = m_workspace.world;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
        foreach (SceneMetadataAssignment assignment in assignments)
        {
            SceneObjectSnapshot snapshot = assignment.target;
            if (snapshot.kind == SceneObjectKind.Scene)
            {
                if (assignment.name is { } name && name != snapshot.name)
                {
                    RenameLocalScene(ResolveLocalTarget<GameScene>(world, snapshot.reference), name, historyName);
                    changed = true;
                }
                continue;
            }
            GameObject target = ResolveLocalTarget<GameObject>(world, snapshot.reference);
            if (assignment.name is { } objectName && objectName != snapshot.name)
            {
                RenameLocalGameObject(target, objectName, historyName);
                changed = true;
            }
            if (assignment.tag?.Trim() is { } tag && tag != snapshot.tag)
            {
                SetLocalGameObjectTag(target, tag, historyName);
                changed = true;
            }
            if (assignment.layer is { } layer && layer.index != snapshot.layerIndex)
            {
                SetLocalGameObjectLayer(target, layer, historyName);
                changed = true;
            }
            if (assignment.active is { } active && active != snapshot.isEnabled)
            {
                SetLocalGameObjectActive(target, active);
                changed = true;
            }
        }
        transaction.Commit();
        return new(changed ? SceneEditStatus.Applied : SceneEditStatus.NoChange);
    }

    private static ScriptExecutionSceneMetadataChange CaptureMetadataChange(SceneMetadataAssignment assignment)
        => new(
            assignment.tag is null ? null : assignment.target.tag,
            assignment.tag?.Trim(),
            assignment.layer is null ? null : assignment.target.layerIndex,
            assignment.layer?.index,
            assignment.name is null ? null : assignment.target.name,
            assignment.name,
            assignment.active is { } active ? new ScriptExecutionSceneEnabledChange(assignment.target.isEnabled!.Value, active) : null
        );
}
