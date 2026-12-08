using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(AssetActionIDs.C_EDIT_DATA_PROPERTY, transactional = true, description = "Replaces a native data asset property.")]
internal sealed class EditDataAssetPropertyAction(DataAssetDocuments documents) : EditorArgumentAction<DataAssetPropertyEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<DataAssetPropertyEdit> context)
        => documents.Apply(context.argument, context.cancellationToken);
}
