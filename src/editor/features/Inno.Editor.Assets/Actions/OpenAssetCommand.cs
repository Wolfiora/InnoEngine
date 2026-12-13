using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.OPEN,
    priority: 100,
    description = "Opens the target asset with its registered Editor or the operating system."
)]
internal sealed class OpenAssetCommand(
    AssetEditingModule edits,
    IEditorActions actions
) : EditorAction<AssetFileEntry>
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
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
    {
        if (!TryGetAssetContext(context, out AssetEditorContext? assetContext) || assetContext is null)
        {
            return new EditorActionAvailability("The asset has no Editor context.");
        }
        return assetContext.isDirectory
               ? new EditorActionAvailability("A folder cannot be opened as an asset.")
               : new EditorActionAvailability();
    }

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => TryGetAssetContext(context, out AssetEditorContext? assetContext) && assetContext is { isDirectory: false }
           ? new EditorActionPresentation(true)
           : new EditorActionPresentation(false);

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
            return new EditorActionResult(EditorActionStatus.TargetUnavailable, "The asset is no longer available.");
        }
        if (edits.pipeline.TryLoad<AssetObject>(new AssetPath(assetContext.relativePath), out AssetObject? asset)
            && asset is not null
        ) {
            var request = new EditorActionRequest(AssetActionIDs.OPEN, [new EditorObjectReference(asset)]);
            return actions.Execute(request, context.cancellationToken);
        }

        return edits.Open(assetContext)
               ? new EditorActionResult(new EditorObjectReference(context.target))
               : new EditorActionResult(EditorActionStatus.Unavailable, "No available editor can open this asset.");
    }

    private bool TryGetAssetContext(
        EditorActionContext<AssetFileEntry> context,
        out AssetEditorContext? assetContext
    ) => edits.TryCreateContext(context.target.assetPath.ToString(), out assetContext);
}
