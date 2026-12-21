using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorQuery("export/status", description = "Reads the current or last export and its operation ID.")]
internal sealed class ExportStatusQuery(EditorExportService exports) : EditorQuery<EditorExportProgress>
{
    /// <inheritdoc/>
    protected override EditorExportProgress Capture(EditorQueryContext context) => exports.progress;
}
