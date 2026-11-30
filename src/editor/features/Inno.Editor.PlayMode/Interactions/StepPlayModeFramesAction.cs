using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_STEP,
    description = "Simulates the requested number of fixed-delta frames of a paused Play session."
)]
internal sealed class StepPlayModeFramesAction(IEditorPlayMode playMode) : EditorArgumentAction<EditorFrameStep>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorFrameStep> context)
        => playMode.isPaused
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Pause Play Mode before stepping frames.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorFrameStep> context)
    {
        if (context.argument.frames is < 1 or > EditorFrameStep.C_MAX_FRAMES)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.InvalidArguments,
                $"Frames must be between 1 and {EditorFrameStep.C_MAX_FRAMES}."
            );
        }
        return playMode.Step(context.argument.frames)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(
                   EditorActionStatus.Unavailable,
                   "The Play Mode request was rejected in state " + playMode.state + "."
               );
    }
}
