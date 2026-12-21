using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction("view/export-game", presentationOnly = true, description = "Opens the game export dialog for building a Player.")]
[EditorMenu("view/export-game", ExportInteractionIDs.MAIN_MENU_AREA, "File/Export as Game...", order: 810)]
internal sealed class OpenGameExportAction(ExportWindowModule window) : EditorAction
{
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
    {
        window.OpenGame();
        return EditorActionResult.Success();
    }
}
