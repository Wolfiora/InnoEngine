using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Changes the captured explicit activation flag of an object, behavior or system.
    /// </summary>
    /// <param name="target">
    /// The scene member snapshot with its previously observed flag.
    /// </param>
    /// <param name="enabled">
    /// Whether the member should be explicitly active or enabled.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before admission; an admitted worker edit is drained.
    /// </param>
    /// <returns>
    /// The addressed owner's outcome.
    /// </returns>
    /// <remarks>
    /// Submit on the Editor owner thread. Play applies the change between simulation steps.
    /// </remarks>
    public ValueTask<SceneEditResult> SetEnabledAsync(
        SceneObjectSnapshot target,
        bool enabled,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(target);
        return SetEnabledAsync([target], enabled, cancellationToken);
    }

    internal SceneEditResult? CheckEnabled(IReadOnlyList<SceneObjectSnapshot> targets)
    {
        if (targets.Count == 0)
        {
            return new(SceneEditStatus.Rejected, "Select at least one activation target.");
        }
        EditorObjectReference first = targets[0].reference;
        bool isPlay = PlayOwnerFor(first) is not null;
        if (isPlay && targets.Count != 1)
        {
            return new(SceneEditStatus.Rejected, "Play activation accepts only one target.");
        }
        var seen = new HashSet<EditorObjectReference>();
        foreach (SceneObjectSnapshot target in targets)
        {
            if (target.reference.runtimeIdentity.domainID != first.runtimeIdentity.domainID)
            {
                return new(SceneEditStatus.Rejected, "Activation targets must belong to one scene world.");
            }
            if (m_queries.FindHierarchyTarget(target.reference) is not { } current)
            {
                return new(SceneEditStatus.TargetUnavailable, "An activation target has retired.");
            }
            if (!current.isEnabled.HasValue || current.isMissing || !seen.Add(current.reference)
                || !isPlay && !current.isEditable
            ) {
                return new(SceneEditStatus.Rejected, "Select distinct editable members with an activation flag.");
            }
            if (current.isEnabled != target.isEnabled)
            {
                return new(SceneEditStatus.Conflict, "The activation flag changed. Read it again.");
            }
        }
        return CheckOwnerAdmission(first);
    }

    internal ValueTask<SceneEditResult> SetEnabledAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        bool enabled,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.Activation(targets, enabled), cancellationToken);

    private ValueTask<SceneEditResult> ApplyActivationAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        bool enabled,
        CancellationToken cancellationToken
    ) {
        if (CheckEnabled(targets) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        string historyName = enabled ? "Enable Scene Members" : "Disable Scene Members";
        if (PlayOwnerFor(targets[0].reference) is { } remote)
        {
            SceneObjectSnapshot target = targets[0];
            long sequence = remote.NextEditSequence();
            var request = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(sequence),
                sequence,
                ScriptExecutionSceneEditOperation.SetEnabled,
                [ToWorkerTarget(target.reference)],
                [],
                enabled: new ScriptExecutionSceneEnabledChange(target.isEnabled!.Value, enabled)
            );
            return SubmitPlayEditAsync(remote, request, historyName, cancellationToken);
        }

        bool changed = false;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(historyName);
        foreach (SceneObjectSnapshot target in targets)
        {
            if (target.isEnabled == enabled)
            {
                continue;
            }
            if (m_queries.FindHierarchyTarget(target.reference) is not { } current || current.isEnabled != target.isEnabled)
            {
                return ValueTask.FromResult(HierarchyConflict());
            }
            EngineObject member = ResolveLocalTarget<EngineObject>(m_workspace.world, target.reference);
            switch (member)
            {
                case GameObject gameObject:
                    SetLocalGameObjectActive(gameObject, enabled);
                    changed = true;
                    break;
                case GameBehavior behavior:
                    changed |= ChangeProperty(behavior, nameof(GameBehavior.enabled), () => behavior.enabled = enabled, historyName);
                    break;
                case GameSystem system when system is not MissingGameSystem:
                    changed |= ChangeProperty(system, nameof(GameSystem.enabled), () => system.enabled = enabled, historyName);
                    break;
                default:
                    return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Rejected, "The member does not support activation."));
            }
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(changed ? SceneEditStatus.Applied : SceneEditStatus.NoChange));
    }
}
