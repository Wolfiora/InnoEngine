using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.FileBrowser;

[EditorAction(FileBrowserInteractionIDs.C_OPEN, FileBrowserInteractionIDs.C_AREA, priority: 100)]
internal sealed class OpenAssetCommand(AssetBrowserModule assets) : EditorAction<AssetFileEntry>
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionState Query(EditorActionContext<AssetFileEntry> context)
    {
        if (!TryGetAssetContext(context, out AssetEditorContext? assetContext) || assetContext is null)
        {
            return EditorActionState.hidden;
        }
        return assetContext.isDirectory ? EditorActionState.hidden : EditorActionState.enabled;
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        if (!TryGetAssetContext(context, out AssetEditorContext? assetContext) || assetContext is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The asset is no longer available.");
        }
        if (assets.edits.pipeline.TryLoad<AssetObject>(
            AssetPath.Parse(assetContext.relativePath),
            out AssetObject? asset
        )
            && asset is not null
        ) {
            EditorActionResult result = context.interactions
                .For(FileBrowserInteractionIDs.C_AREA, asset)
                .Execute(FileBrowserInteractionIDs.C_OPEN, assetContext.relativePath);
            if (result.status is not (EditorActionStatus.NotFound or EditorActionStatus.InvalidArguments))
            {
                return result;
            }
        }

        return assets.edits.Open(assetContext)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "No available editor can open this asset.");
    }

    private bool TryGetAssetContext(
        EditorActionContext<AssetFileEntry> context,
        out AssetEditorContext? assetContext
    ) => assets.edits.TryCreateContext(context.editor, context.target.assetPath.ToString(), out assetContext);
}
