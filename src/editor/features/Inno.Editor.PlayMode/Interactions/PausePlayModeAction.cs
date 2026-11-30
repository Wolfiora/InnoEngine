using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_PAUSE,
    description = "Holds the frames of the playing session until play-mode/resume or play-mode/step."
)]
internal sealed class PausePlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.isPlaying && !playMode.isPaused
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable(playMode.isPaused ? "Play Mode is already paused." : "Play Mode is not playing.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.Pause()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
