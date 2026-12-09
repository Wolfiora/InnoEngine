using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

[EditorHistoryHandler(ShaderFunctionDocuments.HISTORY)]
internal sealed class ShaderFunctionDraftHistory(ShaderFunctionDocuments documents) : EditorHistoryHandler
{
    /// <inheritdoc/>
    protected override void Validate(EditorHistoryChange change) => documents.drafts.ValidateHistoryPayload(change);

    /// <inheritdoc/>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            documents.drafts.ValidateHistory(change, direction);
            return EditorHistoryAvailability.Available();
        }
        catch (Exception error) when (MaterialDocuments.Recoverable(error))
        {
            return EditorHistoryAvailability.Unavailable(error.Message);
        }
    }

    /// <inheritdoc/>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        try
        {
            documents.drafts.ApplyHistory(change, direction);
            return EditorHistoryResult.Success();
        }
        catch (Exception error) when (MaterialDocuments.Recoverable(error))
        {
            return EditorHistoryResult.Failure(error.Message);
        }
    }

    /// <inheritdoc/>
    protected override bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) => documents.drafts.TryMergeHistory(older, newer, out merged);
}
