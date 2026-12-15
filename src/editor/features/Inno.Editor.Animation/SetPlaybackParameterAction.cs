using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.Animation;

[EditorAction(
    "animation/set-playback-parameter",
    transactional = true,
    description = "Sets one input of the addressed animator while Play is paused."
)]
internal sealed class SetPlaybackParameterAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<AnimationPlaybackParameterEdit>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, AnimationPlaybackParameterEdit> context)
        => context.targets.Count == 1
           ? Availability(edits.CheckAnimationParameter(context.target, Change(context.argument)))
           : EditorActionAvailability.Unavailable("Select exactly one projected animator.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, AnimationPlaybackParameterEdit> context)
        => Complete(
            edits.SetAnimationParameterAsync(context.target, Change(context.argument), context.cancellationToken),
            [context.target]
        );

    private static ScriptExecutionAnimationParameterChange Change(AnimationPlaybackParameterEdit argument)
        => new(argument.controllerID, argument.playbackID, argument.parameterID, argument.isFloat, argument.before, argument.after);
}
