using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(AssetActionIDs.C_RENAME)]
internal sealed class RenameAssetAction(AssetEditingModule edits) : EditorAction<AssetFileEntry, string>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<AssetFileEntry, string> context)
    {
        if (context.target.isReadOnly
            || !edits.TryCreateContext(context.editor, context.target.assetPath.ToString(), out AssetEditorContext? asset)
            || asset is null
        ) {
            return new EditorActionState(true, false, unavailableReason: "The asset is unavailable or read-only.");
        }
        EditorValidationResult validation = edits.ValidateRename(asset, context.argument);
        return validation.isValid
               ? EditorActionState.enabled
               : new EditorActionState(true, false, unavailableReason: validation.message);
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, string> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!edits.TryCreateContext(context.editor, context.target.assetPath.ToString(), out AssetEditorContext? asset) || asset is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The asset is no longer available.");
        }
        edits.Rename(asset, context.argument);
        return EditorActionResult.Success();
    }
}
