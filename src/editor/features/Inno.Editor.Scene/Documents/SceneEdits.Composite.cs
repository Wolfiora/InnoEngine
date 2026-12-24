using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Serialization;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    /// <summary>
    /// Duplicates captured object subtrees under their source parents as one History entry.
    /// </summary>
    /// <param name="targets">
    /// Distinct object snapshots from one world. In paused Play, the roots must be nonoverlapping and in one scene.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome with the exact duplicate root references in source order on success.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. In paused Play, references between the copied subtrees resolve to the copied objects.
    /// </remarks>
    public ValueTask<SceneEditResult> DuplicateGameObjectsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.Duplication(targets), cancellationToken);

    /// <summary>
    /// Copies every writable serialized value of a component onto components of the same type as one History entry.
    /// </summary>
    /// <param name="source">
    /// The component whose values are copied.
    /// </param>
    /// <param name="destinations">
    /// The editable components that receive the values.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome and the number of destinations whose values changed.
    /// </returns>
    public ValueTask<SceneEditResult> CopyComponentValuesAsync(
        SceneObjectSnapshot source,
        IReadOnlyList<SceneObjectSnapshot> destinations,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.ComponentCopy(source, destinations), cancellationToken);

    /// <summary>
    /// Applies ordered property assignments to the exact targets as one History entry.
    /// </summary>
    /// <param name="targets">
    /// Distinct snapshots returned by SceneQueries.
    /// </param>
    /// <param name="assignments">
    /// Stable property names and neutral values in application order.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The owning world's authoritative result.
    /// </returns>
    /// <remarks>
    /// While Play is paused, each replacement requires an editable projected property and its exact observed value.
    /// For mixed Play values, pair one replacement per selected target using ScenePropertyAssignment.targetID.
    /// Play accepts only whole values and does not reveal new properties within a batch.
    /// </remarks>
    public ValueTask<SceneEditResult> SetPropertiesAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        CancellationToken cancellationToken = default
    ) => SetPropertiesAsync(targets, assignments, mergeKey: null, cancellationToken);

    internal SceneEditResult? CheckDuplicate(IReadOnlyList<SceneObjectSnapshot> targets)
        => targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote
           ? CheckPlaySubtree(remote, targets)
           : PrepareDuplicate(targets, out _);

    internal SceneEditResult? CheckCopyComponentValues(
        SceneObjectSnapshot source,
        IReadOnlyList<SceneObjectSnapshot> destinations
    ) {
        if (destinations.Count == 0)
        {
            return new(SceneEditStatus.Rejected, "Choose at least one destination component.");
        }
        if (CheckAuthoringTargets([source, .. destinations], SceneObjectKind.Component) is { } failure)
        {
            return failure;
        }
        foreach (SceneObjectSnapshot target in destinations)
        {
            if (target.typeID != source.typeID)
            {
                return new(SceneEditStatus.Rejected, "A destination differs from source type.");
            }
        }
        return source.isMissing || destinations.Any(static target => target.isMissing)
               ? new SceneEditResult(SceneEditStatus.Rejected, "Missing components cannot participate in a copy.")
               : null;
    }

    internal SceneEditResult? CheckPropertyAssignmentSet(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment>? assignments,
        bool preview = false
    ) => PreparePropertyAssignmentSet(targets, assignments, out _, out _, preview);

    internal ValueTask<SceneEditResult> SetPropertiesAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.Properties(targets, assignments, mergeKey), cancellationToken);

    private ValueTask<SceneEditResult> ApplyComponentCopyAsync(
        SceneObjectSnapshot source,
        IReadOnlyList<SceneObjectSnapshot> destinations
    ) {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destinations);
        if (CheckCopyComponentValues(source, destinations) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        SceneWorld world = m_workspace.world;
        GameBehavior from = ResolveLocalTarget<GameBehavior>(world, source.reference);
        GameBehavior[] targets = destinations.Select(target => ResolveLocalTarget<GameBehavior>(world, target.reference)).ToArray();
        if (from is not ISerializable serializable || targets.Any(static target => target is not ISerializable))
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "Every component must be serializable."));
        }
        int changed = CopyLocalComponentValues(from, serializable, targets);
        return ValueTask.FromResult(new SceneEditResult(changed == 0 ? SceneEditStatus.NoChange : SceneEditStatus.Applied)
        {
            changedObjectCount = changed
        });
    }

    private ValueTask<SceneEditResult> ApplyPropertiesAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(assignments);
        if (PreparePropertyAssignmentSet(targets, assignments, out PlaySceneHierarchy? remote, out var properties) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        if (remote is not null)
        {
            return SubmitPlayPropertiesAsync(remote, properties, historyName: null, hierarchyRevision: null, cancellationToken);
        }
        SceneWorld world = m_workspace.world;
        EngineObject[] resolved = targets.Select(target => ResolveLocalTarget<EngineObject>(world, target.reference)).ToArray();
        return ValueTask.FromResult(ApplyLocalProperties(resolved, assignments, mergeKey, cancellationToken));
    }

    private ValueTask<SceneEditResult> ApplyDuplicationAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        const string HISTORY_NAME = "Duplicate GameObject";
        if (targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote)
        {
            if (CheckPlaySubtree(remote, targets) is { } remoteFailure)
            {
                return ValueTask.FromResult(remoteFailure);
            }
            return SubmitPlaySubtreeAsync(
                remote,
                targets,
                ScriptExecutionSceneEditOperation.DuplicateSubtree,
                HISTORY_NAME,
                cancellationToken
            );
        }
        if (PrepareDuplicate(targets, out GameObject[] roots) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        var duplicates = new List<EditorObjectReference>(roots.Length);
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(HISTORY_NAME);
        foreach (GameObject source in roots)
        {
            Guid? selectedBefore = GetSelectionID();
            GameObject duplicate = m_sceneSubtreeSerialization.Duplicate(source, m_workspace.serialization, m_workspace.assets);
            RecordWithRollback(
                () => RecordSubtree(
                    HISTORY_NAME,
                    duplicate,
                    existsBefore: false,
                    existsAfter: true,
                    m_sceneSubtreeSerialization.Capture(duplicate, m_workspace.serialization, m_workspace.assets),
                    [],
                    selectedBefore,
                    duplicate.identity.persistentID
                ),
                () =>
                {
                    if (duplicate.isRuntimeValid && !duplicate.scene.DestroyObject(duplicate))
                    {
                        throw new InvalidOperationException("The unrecorded duplicate could not be removed.");
                    }
                }
            );
            duplicates.Add(EditorObjectReference.Capture(duplicate));
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied) { createdObjects = duplicates.AsReadOnly() });
    }

    private SceneEditResult? PrepareDuplicate(
        IReadOnlyList<SceneObjectSnapshot> targets,
        out GameObject[] roots
    ) {
        roots = [];
        if (targets.Count == 0)
        {
            return new(SceneEditStatus.Rejected, "Select at least one object to duplicate.");
        }
        var seen = new HashSet<EditorObjectReference>();
        var resolved = new GameObject[targets.Count];
        for (int index = 0; index < targets.Count; index++)
        {
            SceneObjectSnapshot target = targets[index];
            if (m_queries.FindHierarchyTarget(target.reference) is not { kind: SceneObjectKind.Object } current)
            {
                return new(SceneEditStatus.TargetUnavailable, "A duplicate source has retired or is not an object.");
            }
            if (current.scene != target.scene || current.hierarchyRevision != target.hierarchyRevision)
            {
                return HierarchyConflict();
            }
            if (!current.isEditable || !seen.Add(target.reference))
            {
                return new(SceneEditStatus.Rejected, "Select distinct editable objects to duplicate.");
            }
            if (!m_workspace.canPersist || PlayOwnerFor(target.reference) is not null)
            {
                return new(SceneEditStatus.Rejected, "Object duplication is only available in Edit Mode.");
            }
            resolved[index] = ResolveLocalTarget<GameObject>(m_workspace.world, target.reference);
        }
        roots = resolved;
        return null;
    }

    private int CopyLocalComponentValues(
        GameBehavior source,
        ISerializable serializable,
        IReadOnlyList<GameBehavior> targets
    ) {
        const string HISTORY_NAME = "Copy Component Values";
        using IDisposable executionScope = m_workspace.EnterSceneExecutionScope();
        (string name, Type type, byte[] data)[] values = m_workspace.serialization.GetProperties(serializable)
            .Where(property => IsCopyable(source, property))
            .Select(property => (
                property.name,
                property.propertyType,
                m_scenePropertySerialization.EncodeValue(
                    source,
                    property.GetValue(),
                    property.propertyType,
                    m_workspace.serialization,
                    m_workspace.assets
                )
            ))
            .ToArray();
        if (values.Length == 0)
        {
            return 0;
        }
        int changed = 0;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(HISTORY_NAME);
        foreach (GameBehavior target in targets)
        {
            Dictionary<string, SerializedProperty> properties = m_workspace.serialization
                .GetProperties((ISerializable)target)
                .ToDictionary(static property => property.name, StringComparer.Ordinal);
            void Apply()
            {
                foreach ((string name, Type type, byte[] data) in values)
                {
                    properties[name].SetValue(
                        m_scenePropertySerialization.DecodeValue(target, data, type, m_workspace.serialization, m_workspace.assets)
                    );
                }
            }
            if (ChangeProperty(target, values[0].name, Apply, HISTORY_NAME))
            {
                changed++;
            }
        }
        transaction.Commit();
        return changed;
    }

    private SceneEditResult? PreparePropertyAssignmentSet(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment>? assignments,
        out PlaySceneHierarchy? remote,
        out ImmutableArray<ScriptExecutionScenePropertyEdit> properties,
        bool preview = false
    ) {
        remote = null;
        properties = default;
        if (targets.Count == 0 || targets.Select(static target => target.reference).Distinct().Count() != targets.Count)
        {
            return new(SceneEditStatus.Rejected, "Select distinct scene targets.");
        }
        if (assignments is null || assignments.Count is 0 or > ScenePropertyAssignments.MAX_ASSIGNMENTS
            || assignments.Any(static assignment => string.IsNullOrWhiteSpace(assignment.property))
        ) {
            return new(
                SceneEditStatus.Rejected,
                $"Between 1 and {ScenePropertyAssignments.MAX_ASSIGNMENTS} named property assignments are required."
            );
        }
        remote = PlayOwnerFor(targets[0].reference);
        if (remote is not null)
        {
            EditorObjectReference[] references = targets.Select(static target => target.reference).ToArray();
            return PreparePlayProperties(remote, references, assignments, out properties, preview);
        }
        if (assignments.Any(static item => item.targetID.HasValue))
        {
            return new(SceneEditStatus.Rejected, "Per-target replacements require paused Play.");
        }
        foreach (SceneObjectSnapshot target in targets)
        {
            if (CheckAuthoringStructure(target) is { } failure)
            {
                return failure;
            }
        }
        foreach (ScenePropertyAssignment assignment in assignments)
        {
            if (assignment.expectedJson is null)
            {
                continue;
            }
            foreach (SceneObjectSnapshot target in targets)
            {
                if (CheckPropertyAssignment(target.reference, assignment) is { } conflict)
                {
                    return conflict;
                }
            }
        }
        return null;
    }

    private bool IsCopyable(
        EngineObject source,
        SerializedProperty property
    ) => property.canWrite
         && (property.visibility & PropertyVisibility.Serialize) != 0
         && (property.visibility & PropertyVisibility.Deserialize) != 0
         && !m_inspectionMetadata.Describe(source, property.name).isReadOnly;
}
