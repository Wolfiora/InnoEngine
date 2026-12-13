using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(PlayModeInteractionIDs.RESUME, description = "Resumes frame simulation of a paused Play session.")]
[EditorToolbarItem(
    PlayModeInteractionIDs.RESUME,
    PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA,
    EditorToolbarIcon.Play,
    "Resume",
    order: -80
)]
internal sealed class ResumePlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => context.area == PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA && !playMode.isPaused
           ? new EditorActionPresentation(false)
           : base.Describe(context);

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.isPaused
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Play Mode is not paused.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.Resume()
           ? new EditorActionResult()
           : new EditorActionResult(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
