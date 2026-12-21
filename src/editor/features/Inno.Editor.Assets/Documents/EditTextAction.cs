using System;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    EditorDocumentActionIDs.EDIT_TEXT,
    transactional = true,
    description = "Replaces open UTF-8 drafts belonging to one text provider without saving their sources."
)]
internal sealed class EditTextAction(IEditorInteractionHost interactions) : EditorArgumentAction<AssetDraftEdit>
{
    private readonly EditorTextDocuments m_text = new();

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetDraftEdit> context)
    {
        if (context.argument.entries is not { Length: > 0 } entries)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Supply at least one text assignment.");
        }
        EditorDocumentContext? document = interactions.documents.documents.FirstOrDefault(item => item.documentID == entries[0].documentID);
        if (document is null || m_text.Find(interactions, document) is not AssetTextDocuments owner)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The text provider is unavailable.");
        }
        return owner.drafts.ApplyEdit(
            context.argument,
            context.operationID == Guid.Empty ? null : $"gesture:{context.operationID:N}",
            context.cancellationToken
        );
    }
}
