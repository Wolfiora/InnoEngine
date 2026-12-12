using System;
using System.IO;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

/// <summary>
/// Handles a source feature's text edit records through its shared asset draft store.
/// </summary>
/// <param name="documents">
/// The feature that owns the source draft and its History protocol.
/// </param>
public abstract class AssetTextDraftHistory(AssetTextDocuments documents) : EditorHistoryHandler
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
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return EditorHistoryAvailability.Unavailable(exception.Message);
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
        catch (Exception exception) when (IsRecoverable(exception))
        {
            return EditorHistoryResult.Failure(exception.Message);
        }
    }

    /// <inheritdoc/>
    protected override bool TryMerge(
        EditorHistoryChange older,
        EditorHistoryChange newer,
        out EditorHistoryChange? merged
    ) => documents.drafts.TryMergeHistory(older, newer, out merged);

    private static bool IsRecoverable(Exception exception)
        => (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException)
           && RetirementPendingException.Find(exception) is null;
}
