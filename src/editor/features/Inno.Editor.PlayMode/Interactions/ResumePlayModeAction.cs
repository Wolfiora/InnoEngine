using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(PlayModeInteractionIDs.C_RESUME, description = "Resumes frame simulation of a paused Play session.")]
[EditorToolbarItem(
    PlayModeInteractionIDs.C_RESUME,
    PlayModeInteractionIDs.C_WORKSPACE_TOOLBAR_AREA,
    EditorToolbarIcon.Play,
    "Resume",
    order: -90
)]
internal sealed class ResumePlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => context.area == PlayModeInteractionIDs.C_WORKSPACE_TOOLBAR_AREA && !playMode.isPaused
           ? EditorActionPresentation.hidden
           : base.Describe(context);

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
