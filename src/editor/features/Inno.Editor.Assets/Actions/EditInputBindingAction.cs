using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.EDIT_INPUT_BINDING,
    transactional = true,
    description = "Reassigns one stable binding in an open Input Action Profile."
)]
internal sealed class EditInputBindingAction(DataAssetDocuments documents) : EditorArgumentAction<InputBindingEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<InputBindingEdit> context)
        => documents.Apply(context.argument, context.cancellationToken);
}
