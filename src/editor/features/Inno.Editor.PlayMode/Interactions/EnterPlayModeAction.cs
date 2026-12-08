using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.C_ENTER,
    description = "Compiles scripts and enters Play Mode with an isolated copy of the open scenes; poll play-mode/state until Playing."
)]
[EditorToolbarItem(
    PlayModeInteractionIDs.C_ENTER,
    PlayModeInteractionIDs.C_WORKSPACE_TOOLBAR_AREA,
    EditorToolbarIcon.Play,
    "Play",
    order: -90
)]
internal sealed class EnterPlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => context.area == PlayModeInteractionIDs.C_WORKSPACE_TOOLBAR_AREA && playMode.isPlaying
           ? EditorActionPresentation.hidden
           : base.Describe(context);

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.state is EditorPlayModeState.Editing or EditorPlayModeState.Failed
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Play Mode is already " + playMode.state + ".");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
        => playMode.EnterPlayMode()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(
               EditorActionStatus.Unavailable,
               "The Play Mode request was rejected in state " + playMode.state + "."
           );
}
