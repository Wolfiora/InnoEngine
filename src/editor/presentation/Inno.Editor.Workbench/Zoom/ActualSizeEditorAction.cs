using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Workbench;

/// <summary>
/// Restores UI zoom to the configured actual size.
/// </summary>
/// <param name="zoom">
/// The zoom used to initialize this instance.
/// </param>
[EditorAction(
    GlobalInteractionIDs.C_ZOOM_RESET,
    description = "Resets the Editor interface zoom to 100 percent."
)]
[EditorMenu(GlobalInteractionIDs.C_ZOOM_RESET, GlobalInteractionIDs.C_MAIN_MENU_AREA, "View/Actual Size", order: 120)]
[EditorShortcut(GlobalInteractionIDs.C_ZOOM_RESET, KeyCode.D0, primary: true)]
internal sealed class ActualSizeEditorAction(EditorZoomModule zoom) : EditorAction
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
        => zoom.isActualSize
           ? EditorActionAvailability.Unavailable("The Editor already uses its actual size.")
           : EditorActionAvailability.available;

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
        => zoom.UseActualSize()
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The current zoom cannot be changed.");
}
