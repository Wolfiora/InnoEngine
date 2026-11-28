using System;
using System.Linq;

namespace Inno.Editor.Interactions;

[EditorAction(EditorDocumentActionIDs.C_SAVE)]
internal sealed class SaveEditorDocumentAction(IEditorDocumentService documents) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<Guid> context)
        => documents.documents.Any(document => document.documentID == context.argument && document.isProviderAvailable)
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "The document or its current provider is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return documents.Save(context.argument)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Failed, "The document provider could not save the source.");
    }
}
