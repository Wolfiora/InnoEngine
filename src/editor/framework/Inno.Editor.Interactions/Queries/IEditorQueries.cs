using System;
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
    /// Captures active panel declarations and visibility in stable panel-ID order, including quarantined contributions.
    /// </summary>
    /// <param name="offset">
    /// The non-negative number of declarations to skip.
    /// </param>
    /// <param name="count">
    /// The positive maximum number of declarations to return.
    /// </param>
    /// <returns>
    /// Detached snapshots; a host without panel contributions returns an empty page.
    /// </returns>
    /// <exception cref="System.ArgumentOutOfRangeException">
    /// The offset or count is invalid.
    /// </exception>
    IReadOnlyList<EditorPanelSnapshot> GetPanels(
        int offset = 0,
        int count = 100
    );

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

    /// <summary>
    /// Captures diagnostics whose verified candidate supplied the specified stable type.
    /// </summary>
    /// <param name="typeID">
    /// The Missing component or system's stable type identity.
    /// </param>
    /// <param name="offset">
    /// The non-negative number of matching diagnostics to skip.
    /// </param>
    /// <param name="count">
    /// The positive maximum number of matching diagnostics to return.
    /// </param>
    /// <returns>
    /// Detached diagnostics with the same publication IDs returned by the unfiltered query.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The type identity is empty.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The page is invalid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The host has no diagnostic source or this is not its owner thread.
    /// </exception>
    IReadOnlyList<EditorDiagnosticSnapshot> GetDiagnosticsForType(
        Guid typeID,
        int offset = 0,
        int count = 100
    );

    /// <summary>
    /// Describes the read-only queries declared by engine features and plugins in the active catalog generation.
    /// </summary>
    /// <param name="query">
    /// An exact identifier filter, or null for every declaration.
    /// </param>
    /// <returns>
    /// Caller-owned descriptors ordered by implementing type.
    /// </returns>
    IReadOnlyList<EditorQueryDescriptor> DescribeQueries(string? query = null);

    /// <summary>
    /// Captures one declared query without recording History or changing domain state.
    /// </summary>
    /// <param name="request">
    /// The query identifier, explicit targets, optional argument and page.
    /// </param>
    /// <returns>
    /// The caller-owned snapshot, or the structured rejection shared with action results.
    /// </returns>
    EditorQueryResult CaptureQuery(EditorQueryRequest request);

    /// <summary>
    /// Captures the pending continuous edits owned by UI gestures, settings sessions and automation clients.
    /// </summary>
    /// <returns>
    /// Caller-owned snapshots; empty when no client owns a pending edit.
    /// </returns>
    IReadOnlyList<EditorOperationSnapshot> GetOperations();
}
