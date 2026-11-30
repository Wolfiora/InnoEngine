using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorAction(
    MaterialActionIDs.C_EDIT_DRAFT,
    transactional = true,
    description = "Applies an edit to the open material draft."
)]
internal sealed class EditMaterialDraftAction(MaterialDocuments documents) : EditorArgumentAction<AssetDraftEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
        => documents.ApplyEdit(context.argument, context.operationID, context.cancellationToken);
}
