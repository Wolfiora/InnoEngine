using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.RENAME,
    transactional = true,
    description = "Renames the target asset or folder and keeps its asset identity."
)]
internal sealed class RenameAssetAction(AssetEditingModule edits) : EditorAction<AssetFileEntry, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, string> context)
    {
        if (context.target.isReadOnly
            || !edits.TryCreateContext(context.target.assetPath.ToString(), out AssetEditorContext? asset)
            || asset is null
        ) {
            return new EditorActionAvailability("The asset is unavailable or read-only.");
        }
        EditorValidationResult validation = edits.ValidateRename(asset, context.argument);
        return validation.isValid
               ? new EditorActionAvailability()
               : new EditorActionAvailability(validation.message);
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!edits.TryCreateContext(context.target.assetPath.ToString(), out AssetEditorContext? asset) || asset is null)
        {
            return new EditorActionResult(EditorActionStatus.TargetUnavailable, "The asset is no longer available.");
        }
        edits.Rename(asset, context.argument);
        return new EditorActionResult();
    }
}
