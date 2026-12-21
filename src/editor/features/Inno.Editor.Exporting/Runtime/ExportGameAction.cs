using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction(
    ExportInteractionIDs.EXPORT_GAME,
    description = "Starts a game export and returns its operation ID. Read export/status for completion."
)]
internal sealed class ExportGameAction(EditorExportService exports) : EditorArgumentAction<GameExport>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<GameExport> context)
        => exports.Submit(context.argument);
}
