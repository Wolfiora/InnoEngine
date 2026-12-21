using System;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

[EditorAction(
    EditorPreviewActionIDs.STEP,
    description = "Advances the target paused isolated scene preview by the requested number of fixed-delta frames."
)]
internal sealed class StepPreviewFramesAction(
    EditorPreviewModule previews,
    EditorPlayModeModule play
) : EditorAction<GameScene, EditorFrameStep>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, EditorFrameStep> context)
    {
        int remaining = context.argument.frames;
        if (remaining is < 1 or > EditorFrameStep.MAX_FRAMES)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                $"Frames must be between 1 and {EditorFrameStep.MAX_FRAMES}."
            );
        }
        GameScene scene = context.target;
        Guid client = context.clientID;
        return play.Schedule(previews.GetPosition(scene).id, client, () =>
        {
            EditorActionResult result = previews.Step(scene, client, 1);
            return !result.succeeded || --remaining == 0 ? result : null;
        }, context.cancellationToken);
    }
}
