using System;
using System.Collections.Immutable;
using System.Linq;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private ScriptExecutionProperty? CaptureAnimation(GameObject target)
    {
        if (!owner.modules.TryGet(out AnimationModule? animation))
        {
            return null;
        }
        const string NAME = nameof(AnimationPlaybackProjection);
        const string LABEL = "Animation Playback";
        try
        {
            AnimationPlaybackProjection[] controllers = animation.CaptureControllers(new AnimationTarget(target.identity));
            if (controllers.Length == 0)
            {
                return null;
            }
            Type type = typeof(AnimationPlaybackProjection[]);
            return new(
                NAME,
                LABEL,
                string.Empty,
                false,
                null,
                null,
                [],
                valueCodec.Describe(type, serialization).Select(ToWireContract).ToImmutableArray(),
                valueCodec.WriteJson(controllers, type, serialization),
                string.Empty,
                "Controller playback is captured by the animation module."
            );
        }
        catch (Exception failure) when (CanRejectProperty(failure))
        {
            return new(NAME, LABEL, string.Empty, false, null, null, [], [], null, failure.Message, failure.Message);
        }
    }

    private ScriptExecutionSceneEditReceipt SetAnimationParameter(ScriptExecutionSceneEdit edit)
    {
        ScriptExecutionAnimationParameterChange change = edit.animationParameter!;
        if (Resolve<GameObject>(edit.targets[0]) is not { } target || !owner.modules.TryGet(out AnimationModule? animation))
        {
            return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
        }
        if (!animation.TryFindController(new AnimationTarget(target.identity), change.controllerID, out AnimationPlaybackHandle handle)
            || !animation.TryGetControllerStatus(handle, out AnimationControllerStatus status)
            || status.playbackID != change.playbackID || !TryRead(out float before) || before != change.before
        ) {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        if (before == change.after)
        {
            return Reply(ScriptExecutionSceneEditState.NoChange);
        }
        bool applied = change.isFloat
                       ? animation.SetFloat(handle, change.parameterID, change.after)
                       : animation.SetBool(handle, change.parameterID, change.after != 0f);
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
                return animation.TryGetFloat(handle, change.parameterID, out value);
            }
            bool found = animation.TryGetBool(handle, change.parameterID, out bool flag);
            value = flag ? 1f : 0f;
            return found;
        }

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state) => new(edit.requestID, state, []);
    }
}
