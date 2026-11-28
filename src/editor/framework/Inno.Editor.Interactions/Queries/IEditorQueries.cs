using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures read-only Editor state on its owner thread without opening transactions or presentation surfaces.
/// </summary>
/// <remarks>
/// Returned snapshots contain neutral values and remain readable after later edits or plugin retirement.
/// Pages describe one capture; callers refresh when editing or publication changes their source state.
/// </remarks>
public interface IEditorQueries
{
    /// <summary>
    /// Captures the current ordered selection and its revision.
    /// </summary>
    /// <returns>
    /// A neutral snapshot with references usable in explicit action requests.
    /// </returns>
    EditorSelectionSnapshot GetSelection();

    /// <summary>
    /// Captures committed history counts, next-operation availability and fault state.
    /// </summary>
    /// <returns>
    /// An immutable summary without history payloads or handlers.
    /// </returns>
    EditorHistorySnapshot GetHistory();

    /// <summary>
    /// Captures a page of currently open documents in document-identity order.
    /// </summary>
    /// <param name="offset">
    /// Number of documents to skip; must be non-negative.
    /// </param>
    /// <param name="count">
    /// Maximum number of documents to return; must be positive.
    /// </param>
    /// <returns>
    /// Independently owned document snapshots; reading does not open, save or close documents.
    /// </returns>
    IReadOnlyList<EditorDocumentSnapshot> GetDocuments(
        int offset = 0,
        int count = 100
    );

    /// <summary>
    /// Captures a page of current diagnostic entries in producer-identity and report order.
    /// </summary>
    /// <param name="offset">
    /// Number of individual diagnostics to skip; must be non-negative.
    /// </param>
    /// <param name="count">
    /// Maximum number of individual diagnostics to return; must be positive.
    /// </param>
    /// <returns>
    /// Neutral diagnostics with their producer identities, without subscribing a sink or acknowledging errors.
    /// </returns>
    /// <exception cref="System.InvalidOperationException">
    /// The host did not supply a diagnostic source.
    /// </exception>
    IReadOnlyList<EditorDiagnosticSnapshot> GetDiagnostics(
        int offset = 0,
        int count = 100
    );
}
