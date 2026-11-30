using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_RENAME,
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
            return EditorActionAvailability.Unavailable("The asset is unavailable or read-only.");
        }
        EditorValidationResult validation = edits.ValidateRename(asset, context.argument);
        return validation.isValid
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable(validation.message);
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!edits.TryCreateContext(context.target.assetPath.ToString(), out AssetEditorContext? asset) || asset is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The asset is no longer available.");
        }
        edits.Rename(asset, context.argument);
        return EditorActionResult.Success();
    }
}
