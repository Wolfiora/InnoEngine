using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorModal("asset-sample-import.progress", "Importing Sample", order: 110)]
internal sealed class AssetSampleImportModal(AssetSampleImportModule imports) : EditorProgressModal
{
    /// <inheritdoc/>
    public override bool isVisible => imports.isBusy;

    /// <inheritdoc/>
    public override EditorModalProgress progress
    {
        get
        {
            AssetSampleImportProgress snapshot = imports.progress;
            return new(snapshot.operationID, snapshot.status, snapshot.fraction, !snapshot.cancellationRequested);
        }
    }

    /// <inheritdoc/>
    public override void Cancel(long operationID) => imports.Cancel(operationID);
}
