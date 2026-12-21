using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction("assets/refresh", description = "Reconciles external file changes and refreshes the source catalog.")]
internal sealed class RefreshAssetsAction(AssetEditingModule assets) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        assets.pipeline.Rescan();
        return EditorActionResult.Success();
    }
}
