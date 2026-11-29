using Inno.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_OPEN,
    description = "Opens the target asset in the Editor document that owns its type."
)]
internal sealed class OpenAssetEditorAction(AssetEditingModule edits) : EditorAction<AssetObject>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetObject> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!edits.TryCreateContext(context.target.assetPath.ToString(), out AssetEditorContext? asset) || asset is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The asset source is unavailable.");
        }
        return edits.Open(asset)
               ? EditorActionResult.Success(EditorObjectReference.Capture(context.target))
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "No available editor can open this asset.");
    }
}
