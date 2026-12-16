using System;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.UI;

[EditorAction(UIDocumentDrafts.EDIT, transactional = true, description = "Replaces the current UI document text draft.")]
internal sealed class EditUIDocumentTextAction(UIDocumentDrafts documents) : EditorArgumentAction<AssetDraftEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
        => documents.drafts.ApplyEdit(
            context.argument,
            context.operationID == Guid.Empty ? null : "gesture:" + context.operationID.ToString("N"),
            context.cancellationToken
        );
}
