using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

[EditorAction(EditorDocumentActionIDs.C_REVERT, transactional = true)]
internal sealed class RevertEditorDocumentsAction(IEditorDocumentService documents) : EditorArgumentAction<Guid[]>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<Guid[]> context)
    {
        if (context.argument.Length != 0 && context.argument.All(documents.CanRevert))
        {
            return EditorActionState.enabled;
        }
        return new EditorActionState(
            true,
            false,
            unavailableReason: "Every document must have a provider supporting reversible restoration."
        );
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid[]> context)
    {
        var seen = new HashSet<Guid>();
        foreach (Guid id in context.argument)
        {
            if (!seen.Add(id))
            {
                return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Each document must occur only once.");
            }
        }
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Restore Documents");
        foreach (Guid id in context.argument)
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            if (!documents.Revert(id))
            {
                return EditorActionResult.Failure(EditorActionStatus.Failed, "The document provider could not restore the source.");
            }
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
