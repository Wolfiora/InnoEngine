using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorHistoryHandler(AnimationDocuments.HISTORY)]
internal sealed class AnimationDraftHistory(AnimationDocuments documents) : EditorHistoryHandler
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
        catch (Exception error) when (AnimationDocuments.IsRecoverable(error))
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
        catch (Exception error) when (AnimationDocuments.IsRecoverable(error))
        {
            return EditorHistoryResult.Failure(error.Message);
        }
    }
}
