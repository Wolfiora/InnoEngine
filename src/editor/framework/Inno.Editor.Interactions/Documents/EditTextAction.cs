using System.Linq;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorDocumentActionIDs.EDIT_TEXT,
    transactional = true,
    description = "Replaces open UTF-8 drafts belonging to one text provider without saving their sources."
)]
internal sealed class EditTextAction(IEditorInteractionHost interactions) : EditorArgumentAction<EditorTextBatch>
{
    private readonly EditorTextDocuments m_text = new();

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorTextBatch> context)
    {
        if (context.argument.entries is not { Length: > 0 } entries)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Supply at least one text assignment.");
        }
        EditorDocumentContext? document = interactions.documents.documents.FirstOrDefault(item => item.documentID == entries[0].documentID);
        if (document is null || m_text.Find(interactions, document) is not { } owner)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The text provider is unavailable.");
        }
        return owner.ApplyText(context);
    }
}
