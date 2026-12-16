using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Animation;

[EditorAction(
    "animation/set-playback-parameter",
    transactional = true,
    description = "Sets one input of the addressed controller while Play is paused."
)]
internal sealed class SetPlaybackParameterAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<AnimationPlaybackParameterEdit>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, AnimationPlaybackParameterEdit> context)
        => context.targets.Count == 1
           ? Availability(edits.CheckAnimationParameter(context.target, context.argument))
           : EditorActionAvailability.Unavailable("Select exactly one projected scene object.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, AnimationPlaybackParameterEdit> context)
        => Complete(
            edits.SetAnimationParameterAsync(context.target, context.argument, context.cancellationToken),
            [context.target]
        );
}
