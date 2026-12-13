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
            return new EditorHistoryAvailability();
        }
        catch (Exception error) when (documents.IsRecoverable(error))
        {
            return new EditorHistoryAvailability(error.Message);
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
            return new EditorHistoryResult();
        }
        catch (Exception error) when (documents.IsRecoverable(error))
        {
            return new EditorHistoryResult(error.Message);
        }
    }
}
