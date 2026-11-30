using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.C_STEP,
    description = "Advances the target paused isolated scene preview by the requested number of fixed-delta frames."
)]
internal sealed class StepPreviewFramesAction(EditorPreviewModule previews) : EditorAction<GameScene, EditorFrameStep>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorFrameStep> context)
        => context.argument.frames is < 1 or > EditorFrameStep.C_MAX_FRAMES
           ? EditorActionResult.Failure(
               EditorActionStatus.InvalidArguments,
               $"Frames must be between 1 and {EditorFrameStep.C_MAX_FRAMES}."
           )
           : previews.Step(context.target, context.clientID, context.argument.frames, pause: false);
}
