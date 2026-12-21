using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorAction(
    PlayModeInteractionIDs.TOGGLE_PLAY_MODE,
    presentationOnly = true,
    description = "Enters Play Mode from editing, or exits Play Mode while compiling, preparing or playing."
)]
[EditorToolbarItem(
    PlayModeInteractionIDs.TOGGLE_PLAY_MODE,
    PlayModeInteractionIDs.MAIN_MENU_AREA,
    EditorToolbarIcon.Play,
    "Enter Play Mode",
    activeIcon: EditorToolbarIcon.Stop
)]
[EditorToolbarItem(
    PlayModeInteractionIDs.TOGGLE_PLAY_MODE,
    PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA,
    EditorToolbarIcon.Play,
    "Play",
    order: -90,
    activeIcon: EditorToolbarIcon.Stop
)]
[EditorShortcut(PlayModeInteractionIDs.TOGGLE_PLAY_MODE, KeyCode.P, primary: true)]
internal sealed class TogglePlayModeAction(IEditorPlayMode playMode) : EditorAction
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => playMode.state switch
    {
        EditorPlayModeState.Editing or EditorPlayModeState.Compiling or EditorPlayModeState.Playing or EditorPlayModeState.Failed
            => EditorActionAvailability.available,
        EditorPlayModeState.Preparing when context.area == PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA
            => EditorActionAvailability.available,
        EditorPlayModeState.Preparing => EditorActionAvailability.Unavailable("Play Mode is still preparing."),
        EditorPlayModeState.Stopping => EditorActionAvailability.Unavailable("Edit Mode is still being restored."),
        _ => EditorActionAvailability.Unavailable("Play Mode is unavailable in this Editor session.")
    };

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context)
    {
        bool workspace = context.area == PlayModeInteractionIDs.WORKSPACE_TOOLBAR_AREA;
        return playMode.state switch
        {
            EditorPlayModeState.Editing => new EditorActionPresentation(displayName: workspace ? "Play" : "Enter Play Mode"),
            EditorPlayModeState.Compiling => new EditorActionPresentation(isChecked: true, displayName: "Cancel Script Compilation Wait"),
            EditorPlayModeState.Preparing => new EditorActionPresentation(
                isChecked: true,
                displayName: workspace ? "Stop" : "Preparing Play Mode"
            ),
            EditorPlayModeState.Playing => new EditorActionPresentation(
                isChecked: true,
                displayName: workspace ? "Stop" : "Return to Edit Mode"
            ),
            EditorPlayModeState.Stopping => new EditorActionPresentation(isChecked: true, displayName: "Restoring Edit Mode"),
            EditorPlayModeState.Failed => new EditorActionPresentation(displayName: "Retry Play Mode"),
            _ => EditorActionPresentation.hidden
        };
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        bool accepted = playMode.state is EditorPlayModeState.Compiling or EditorPlayModeState.Preparing or EditorPlayModeState.Playing
                        ? playMode.ExitPlayMode()
                        : playMode.EnterPlayMode();
        return accepted
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The Play Mode transition was rejected.");
    }
}
