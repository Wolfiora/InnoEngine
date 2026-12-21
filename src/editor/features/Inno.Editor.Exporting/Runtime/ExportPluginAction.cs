using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction(
    ExportInteractionIDs.EXPORT_PLUGIN,
    description = "Starts a plugin export and returns its operation ID. Read export/status for completion."
)]
internal sealed class ExportPluginAction(EditorExportService exports) : EditorArgumentAction<PluginExport>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<PluginExport> context)
        => exports.Submit(context.argument);
}
