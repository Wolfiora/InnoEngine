using Inno.Runtime;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private ScriptExecutionSceneEditReceipt SetAnimationParameter(ScriptExecutionSceneEdit edit)
    {
        ScriptExecutionAnimationParameterChange change = edit.animationParameter!;
        if (Resolve<PropertyAnimator>(edit.targets[0]) is not { } animator)
        {
            return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
        }
        if (animator.controller is not { isMissing: false } controller || controller.identity.persistentID != change.controllerID
            || animator.playbackStatus.playbackID != change.playbackID || !TryRead(out float before) || before != change.before
        ) {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        if (before == change.after)
        {
            return Reply(ScriptExecutionSceneEditState.NoChange);
        }
        bool applied = change.isFloat
                       ? animator.SetFloat(change.parameterID, change.after)
                       : animator.SetBool(change.parameterID, change.after != 0f);
        if (!applied || !TryRead(out float after))
        {
            return Reply(ScriptExecutionSceneEditState.Fault);
        }
        return new(
            edit.requestID,
            ScriptExecutionSceneEditState.Applied,
            [],
            animationParameter: change with { before = before, after = after }
        );

        bool TryRead(out float value)
        {
            if (change.isFloat)
            {
                return animator.TryGetFloat(change.parameterID, out value);
            }
            bool found = animator.TryGetBool(change.parameterID, out bool flag);
            value = flag ? 1f : 0f;
            return found;
        }

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state) => new(edit.requestID, state, []);
    }
}
