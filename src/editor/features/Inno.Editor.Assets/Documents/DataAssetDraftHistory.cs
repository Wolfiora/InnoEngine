using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorHistoryHandler(DataAssetDocuments.HISTORY)]
internal sealed class DataAssetDraftHistory(DataAssetDocuments documents) : EditorHistoryHandler
{
    private readonly DataAssetPolicy m_dataAssetPolicy = new();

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
        catch (Exception error) when (m_dataAssetPolicy.Recoverable(error))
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
        catch (Exception error) when (m_dataAssetPolicy.Recoverable(error))
        {
            return new EditorHistoryResult(error.Message);
        }
    }
}
