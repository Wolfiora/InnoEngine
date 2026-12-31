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
    /// Replaces an exact captured property through the owning scene world.
    /// </summary>
    /// <typeparam name="T">
    /// The property's exact declared value type.
    /// </typeparam>
    /// <param name="property">
    /// A current snapshot returned by SceneQueries.
    /// </param>
    /// <param name="value">
    /// The proposed value, without borrowed engine object references.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the request.
    /// </param>
    /// <returns>
    /// The owning world's authoritative result.
    /// </returns>
    public ValueTask<SceneEditResult> SetPropertyAsync<T>(
        ScenePropertySnapshot property,
        T value,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(property);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (m_queries.FindHierarchyTarget(property.target) is null)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.TargetUnavailable, "The exact property owner has retired."));
        }
        if (property.json is null || property.contracts.Count == 0)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "The property value is unavailable."));
        }
        ScenePropertyAssignment assignment;
        try
        {
            assignment = Assign(property, value);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, exception.Message));
        }
        return SetPropertyAsync([property.target], assignment, mergeKey: null, cancellationToken);
    }

    /// <summary>
    /// Encodes a typed replacement for a single property or an atomic batch.
    /// </summary>
    /// <typeparam name="T">
    /// Exact declared value type.
    /// </typeparam>
    /// <param name="property">
    /// The captured field, including its comparison value.
    /// </param>
    /// <param name="value">
    /// Proposed replacement.
    /// </param>
    /// <returns>
    /// A detached assignment checked again by the scene owner on submission.
    /// </returns>
    public ScenePropertyAssignment Assign<T>(
        ScenePropertySnapshot property,
        T value
    ) {
        ArgumentNullException.ThrowIfNull(property);
        Type type = typeof(T);
        if (property.json is null || property.contracts.Count == 0
            || m_editorValueCodec.Describe(type, serialization: null)[0].contract != property.contracts[0].contract
        ) {
            throw new ArgumentException("The proposed value does not match a readable field.", nameof(value));
        }
        using IDisposable? scope = PlayOwnerFor(property.target) is null ? m_workspace.EnterSceneExecutionScope() : null;
        // Detached assignments can carry deployed asset IDs, but never borrow a live scene object.
        var references = new ScenePropertyReferences(null, m_workspace, m_interactions);
        string json = m_editorValueCodec.WriteJson(value, type, m_workspace.serialization, references);
        ScenePropertyAssignment assignment = ScenePropertySelection.PropertyAssignment(property, json);
        assignment.expectedJson = property.json;
        return assignment;
    }

    /// <summary>
    /// Starts a reversible edit on the Editor owner thread. Dispose unfinished gestures to cancel them.
    /// </summary>
    /// <param name="property">
    /// Exact field to bind for the duration of the gesture.
    /// </param>
    /// <returns>
    /// A client of the shared action and history protocol.
    /// </returns>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public ScenePropertyEdit BeginPropertyEdit(ScenePropertySnapshot property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return new ScenePropertyEdit(this, m_interactions, property);
    }

    internal SceneEditResult? CheckPropertyAssignments(
        IReadOnlyList<EditorObjectReference> targets,
        ScenePropertyAssignment assignment,
        bool preview = false
    ) {
        if (targets.Count == 0 || targets.Distinct().Count() != targets.Count)
        {
            return new(SceneEditStatus.Rejected, "Select distinct current scene objects.");
        }
        EditorObjectReference first = targets[0];
        if (PlayOwnerFor(first) is { } remote)
        {
            return PreparePlayProperties(remote, targets, [assignment], out _, preview);
        }
        foreach (EditorObjectReference target in targets)
        {
            if (target.runtimeIdentity.domainID != first.runtimeIdentity.domainID)
            {
                return new(SceneEditStatus.Rejected, "Property targets must belong to one scene world.");
            }
            if (CheckPropertyAssignment(target, assignment) is { } failure)
            {
                return failure;
            }
        }
        return null;
    }

    internal EditorActionResult? PreviewProperties(
        EditorActionContext context,
        EditorObjectReference[] targets,
        IReadOnlyList<ScenePropertyAssignment> assignments
    ) {
        if (context.operationID == Guid.Empty || targets.Length == 0 || PlayOwnerFor(targets[0]) is not { } remote)
        {
            return null;
        }
        if (PreparePlayProperties(remote, targets, assignments, out var properties, preview: true) is { } failure)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, failure.message ?? "The property changed.");
        }
        string key = string.Concat(properties.Select(static entry => $"{entry.change.name.Length}:{entry.change.name}"));
        if (remote.session.isRunning || m_liveEdit is not null)
        {
            return UpdateLiveEdit(context, remote, targets, properties, key);
        }
        if (remote.session.active is not { } identity || !context.TryStagePreview(key, out CancellationToken lifetime))
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Use one property set per paused gesture.");
        }
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(1),
            1,
            ScriptExecutionSceneEditOperation.SetProperties,
            [],
            [],
            properties: properties
        );
        return remote.session.TryPreviewProperties(identity, request, lifetime)
               ? EditorActionResult.Success(targets)
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The worker cannot preview these properties.");
    }

    internal ValueTask<SceneEditResult> SetPropertyAsync(
        IReadOnlyList<EditorObjectReference> targets,
        ScenePropertyAssignment assignment,
        string? mergeKey,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.SingleProperty(targets, assignment, mergeKey), cancellationToken);

    private ValueTask<SceneEditResult> ApplySinglePropertyAsync(
        IReadOnlyList<EditorObjectReference> targets,
        ScenePropertyAssignment assignment,
        string? mergeKey,
        CancellationToken cancellationToken
    ) {
        if (targets.Count != 0 && PlayOwnerFor(targets[0]) is { } remote)
        {
            if (PreparePlayProperties(remote, targets, [assignment], out var properties) is { } rejected)
            {
                return ValueTask.FromResult(rejected);
            }
            return SubmitPlayPropertiesAsync(remote, properties, historyName: null, hierarchyRevision: null, cancellationToken);
        }
        if (CheckPropertyAssignments(targets, assignment) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        var local = new EngineObject[targets.Count];
        for (int index = 0; index < local.Length; index++)
        {
            if (FindLocalPropertyTarget(targets[index]) is not { } target)
            {
                return ValueTask.FromResult(
                    new SceneEditResult(SceneEditStatus.TargetUnavailable, "The exact property owner has retired.")
                );
            }
            local[index] = target;
        }
        return ValueTask.FromResult(ApplyLocalProperties(local, [assignment], mergeKey, cancellationToken));
    }

    private SceneEditResult? CheckPropertyAssignment(
        EditorObjectReference reference,
        ScenePropertyAssignment assignment,
        bool preview = false
    ) {
        if (PlayOwnerFor(reference) is { } remote)
        {
            if (remote.Find(reference) is not { isMissing: false })
            {
                return new(SceneEditStatus.TargetUnavailable, "The target is not in the current Play projection.");
            }
            if (remote.FindProperty(reference, assignment.property) is not { json: { } value } row
                || row.contracts.Count == 0
            ) {
                // A one-shot query releases its lease before the caller can submit a change.
                // The worker always rechecks the exact target, contract, permission and expected value.
                if (assignment.expectedJson is not { Length: > 0 and <= ScriptExecutionPropertyChange.VALUE_LIMIT }
                    || assignment.json is not { Length: > 0 and <= ScriptExecutionPropertyChange.VALUE_LIMIT }
                    || assignment.componentName is not null || string.IsNullOrEmpty(assignment.valueContract)
                ) {
                    return new(SceneEditStatus.Rejected, "The property projection is not available.");
                }
                return preview && (remote.session.canSubmitPropertyEdit || m_liveEdit is not null)
                       ? null
                       : CheckOwnerAdmission(reference, property: true);
            }
            if (row.requiresPause && remote.session.isRunning)
            {
                return new(SceneEditStatus.Rejected, "Pause Play to edit this property.");
            }
            if (row.inspection.isReadOnly)
            {
                return new(SceneEditStatus.Rejected, row.readOnlyReason);
            }
            if (assignment.valueContract != row.contracts[0].contract
                || (!preview || m_liveEdit is null) && assignment.expectedJson != value
            ) {
                return new(SceneEditStatus.Conflict, "The projected property value or contract has changed.");
            }
            if (assignment.json is not { Length: > 0 and <= ScriptExecutionPropertyChange.VALUE_LIMIT }
                || assignment.componentName is not null
            ) {
                return new(SceneEditStatus.Rejected, "Play requires a bounded JSON replacement for the whole property.");
            }
            return preview && (remote.session.canSubmitPropertyEdit || m_liveEdit is not null)
                   ? null
                   : CheckOwnerAdmission(reference, property: true);
        }

        if (assignment.targetID.HasValue)
        {
            return new(SceneEditStatus.Rejected, "Per-target replacements require Play.");
        }
        if (m_queries.FindHierarchyTarget(reference) is not { } current)
        {
            return new(SceneEditStatus.TargetUnavailable, "The exact property owner has retired.");
        }
        if (!current.isEditable)
        {
            return new(SceneEditStatus.Rejected, "The property target's world is read-only.");
        }
        if (FindLocalPropertyTarget(reference) is not { } local)
        {
            return new(SceneEditStatus.TargetUnavailable, "The exact property owner has retired.");
        }
        try
        {
            ValidatePropertyAssignment(local, assignment);
            if (assignment.expectedJson is { } expected)
            {
                foreach (ScenePropertySnapshot row in m_queries.GetProperties(reference, count: 1000))
                {
                    if (row.inspection.name == assignment.property && row.json == expected)
                    {
                        return null;
                    }
                }
                return new(SceneEditStatus.Conflict, "The captured property value has changed.");
            }
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return new(SceneEditStatus.Rejected, exception.Message);
        }
    }

    private SceneEditResult? PreparePlayProperties(
        PlaySceneProjection remote,
        IReadOnlyList<EditorObjectReference> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        out ImmutableArray<ScriptExecutionScenePropertyEdit> properties,
        bool preview = false
    ) {
        properties = default;
        bool paired = assignments.Any(static item => item.targetID.HasValue);
        int width = paired ? 1 : targets.Count;
        if (assignments.Count == 0 || width > ScriptExecutionSceneEdit.PROPERTY_LIMIT / assignments.Count
            || targets.Distinct().Count() != targets.Count
        ) {
            return new(SceneEditStatus.Rejected, "Select a bounded set of distinct Play property replacements.");
        }
        if (targets.Any(target => PlayOwnerFor(target) != remote))
        {
            return new(SceneEditStatus.Rejected, "Property targets must belong to one scene world.");
        }
        if (paired)
        {
            HashSet<Guid> selected = targets.Select(static item => item.persistentID).ToHashSet();
            if (selected.Count != targets.Count || targets.Count != assignments.Count
                || assignments.Any(item => item.property != assignments[0].property || item.targetID is null)
                || !selected.SetEquals(assignments.Select(static item => item.targetID.GetValueOrDefault()))
            ) {
                return new(SceneEditStatus.Rejected, "Pair one replacement of the same property with each selected target.");
            }
        }
        else if (assignments.Select(static item => item.property).Distinct(StringComparer.Ordinal).Count() != assignments.Count)
        {
            return new(SceneEditStatus.Rejected, "Choose distinct Play properties.");
        }
        ImmutableArray<ScriptExecutionScenePropertyEdit>.Builder builder = ImmutableArray.CreateBuilder<ScriptExecutionScenePropertyEdit>(
            width * assignments.Count
        );
        foreach (ScenePropertyAssignment assignment in assignments)
        {
            foreach (EditorObjectReference target in targets)
            {
                if (paired && target.persistentID != assignment.targetID)
                {
                    continue;
                }
                if (CheckPropertyAssignment(target, assignment, preview) is { } failure)
                {
                    return failure;
                }
                builder.Add(
                    new ScriptExecutionScenePropertyEdit(
                        ToWorkerTarget(target),
                        new ScriptExecutionPropertyChange(
                            assignment.property,
                            assignment.valueContract,
                            assignment.expectedJson!,
                            assignment.json!
                        )
                    )
                );
            }
        }
        properties = builder.MoveToImmutable();
        return null;
    }

    private ValueTask<SceneEditResult> SubmitPlayPropertiesAsync(
        PlaySceneProjection remote,
        ImmutableArray<ScriptExecutionScenePropertyEdit> properties,
        string? historyName,
        ScriptExecutionSceneRevision? hierarchyRevision,
        CancellationToken cancellationToken
    ) {
        long sequence = remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            ScriptExecutionSceneEditOperation.SetProperties,
            [],
            hierarchyRevision is { } revision ? [revision] : [],
            properties: properties
        );
        if (request.Encode().Length > ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT)
        {
            return ValueTask.FromResult(
                new SceneEditResult(SceneEditStatus.Rejected, "The property replacements exceed the Play edit limit.")
            );
        }
        historyName ??= properties.Length == 1 ? "Change " + properties[0].change.name : "Change Properties";
        return SubmitPlayEditAsync(remote, request, historyName, cancellationToken);
    }

    private EngineObject? FindLocalPropertyTarget(EditorObjectReference reference)
        => m_workspace.localWorld?.FindCommitted<EngineObject>(reference.runtimeIdentity) is { } target
           && target.identity.persistentID == reference.persistentID ? target : null;
}
