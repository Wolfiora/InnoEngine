using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Rendering;

[EditorAction(
    PipelineActionIDs.C_EDIT_DRAFT,
    transactional = true,
    description = "Applies an edit to the open render pipeline draft."
)]
internal sealed class EditPipelineDraftAction(PipelineDocuments documents) : EditorArgumentAction<AssetDraftEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
        => documents.ApplyEdit(context.argument, context.operationID, context.cancellationToken);
}
