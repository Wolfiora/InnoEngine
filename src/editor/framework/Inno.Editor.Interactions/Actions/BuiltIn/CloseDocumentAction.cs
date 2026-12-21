using System;
using System.Linq;

namespace Inno.Editor.Interactions;

[EditorAction("documents/close", description = "Closes a clean document. Save or revert outstanding changes first.")]
internal sealed class CloseDocumentAction(IEditorDocumentService documents) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
    {
        EditorDocumentContext? document = documents.documents.FirstOrDefault(item => item.documentID == context.argument);
        if (document is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The document is no longer open.");
        }
        if (document.isDirty)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Save or revert the document before closing it.");
        }
        return documents.Close(document.documentID, EditorDocumentCloseMode.Discard)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Failed, "The provider could not close the document.");
    }
}
