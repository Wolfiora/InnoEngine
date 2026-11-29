using System;
using System.Linq;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorDocumentActionIDs.C_SAVE,
    description = "Saves the target Editor documents."
)]
internal sealed class SaveEditorDocumentAction(IEditorDocumentService documents) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<Guid> context)
        => documents.documents.Any(document => document.documentID == context.argument && document.isProviderAvailable)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The document or its current provider is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return documents.Save(context.argument)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Failed, "The document provider could not save the source.");
    }
}
