using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(PlayModeInteractionIDs.C_RESUME, description = "Resumes frame simulation of a paused Play session.")]
internal sealed class ResumePlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.isPaused
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Play Mode is not paused.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.Resume()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
