using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction("assets/invoke", description = "Runs a declared plugin command against an exact draft revision without saving.")]
internal sealed class InvokeAssetAction(DataAssetDocuments documents) : EditorArgumentAction<AssetInvocation>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetInvocation> context)
        => documents.Invoke(context.argument, context.cancellationToken);
}
