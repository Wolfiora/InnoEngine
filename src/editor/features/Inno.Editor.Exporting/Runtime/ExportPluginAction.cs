using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction(
    ExportInteractionIDs.C_EXPORT_PLUGIN,
    description = "Opens the plugin export dialog for packaging a plugin."
)]
[EditorMenu(
    ExportInteractionIDs.C_EXPORT_PLUGIN,
    ExportInteractionIDs.C_MAIN_MENU_AREA,
    "File/Export as Plugin...",
    order: 800,
    separatorBefore: true
)]
internal sealed class ExportPluginAction(ExportWindowModule window) : EditorAction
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
        window.OpenPlugin();
        return EditorActionResult.Success();
    }
}
