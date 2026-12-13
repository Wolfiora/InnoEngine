using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.STEP,
    description = "Simulates the requested number of fixed-delta frames of a paused Play session."
)]
internal sealed class StepPlayModeFramesAction(IEditorPlayMode playMode) : EditorArgumentAction<EditorFrameStep>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorFrameStep> context)
        => playMode.isPaused
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Pause Play Mode before stepping frames.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorFrameStep> context)
    {
        if (context.argument.frames is < 1 or > EditorFrameStep.MAX_FRAMES)
        {
            return new EditorActionResult(
                EditorActionStatus.InvalidArguments,
                $"Frames must be between 1 and {EditorFrameStep.MAX_FRAMES}."
            );
        }
        return playMode.Step(context.argument.frames)
               ? new EditorActionResult()
               : new EditorActionResult(
                   EditorActionStatus.Unavailable,
                   "The Play Mode request was rejected in state " + playMode.state + "."
               );
    }
}
