using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Workbench;

/// <summary>
/// Decreases UI zoom by one multiple of the configured actual size.
/// </summary>
/// <param name="zoom">
/// The zoom used to initialize this instance.
/// </param>
[EditorAction(
    GlobalInteractionIDs.C_ZOOM_OUT,
    description = "Decreases the Editor interface zoom."
)]
[EditorMenu(GlobalInteractionIDs.C_ZOOM_OUT, GlobalInteractionIDs.C_MAIN_MENU_AREA, "View/Zoom Out", order: 110)]
[EditorShortcut(GlobalInteractionIDs.C_ZOOM_OUT, KeyCode.Minus, primary: true)]
internal sealed class ZoomOutEditorAction(EditorZoomModule zoom) : EditorAction
{
    /// <summary>
    /// Evaluates the operation's current availability and presentation state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => zoom.canZoomOut
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The Editor is already at its minimum zoom.");

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
        => zoom.ZoomOut()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The current zoom cannot be changed.");
}
