using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction("export/cancel", description = "Cancels only the specified active export.")]
internal sealed class CancelExportAction(EditorExportService exports) : EditorArgumentAction<long>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<long> context)
    {
        EditorExportProgress progress = exports.progress;
        if (!progress.isBusy || progress.operationID != context.argument)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "That export is no longer active.");
        }
        exports.Cancel(context.argument);
        return EditorActionResult.Success();
    }
}
