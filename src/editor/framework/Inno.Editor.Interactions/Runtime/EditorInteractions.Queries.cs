using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private readonly DiagnosticHub? m_queryDiagnostics;

    /// <inheritdoc/>
    public EditorSelectionSnapshot GetSelection()
    {
        EnsureActionOwner();
        return selection.Capture();
    }

    /// <inheritdoc/>
    public EditorHistorySnapshot GetHistory()
    {
        EnsureActionOwner();
        using ActionInvocation invocation = EnterActionScope();
        return m_history.Capture();
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorPanelSnapshot> GetPanels(
        int offset = 0,
        int count = 100
    ) {
        EnsureActionOwner();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        using ActionInvocation invocation = EnterActionScope();
        return m_catalog?.CapturePanels(offset, count) ?? [];
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorDocumentSnapshot> GetDocuments(
        int offset = 0,
        int count = 100
    ) {
        EnsureActionOwner();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return Array.AsReadOnly(
            documents.documents
                .OrderBy(static document => document.documentID)
                .Skip(offset)
                .Take(count)
                .Select(static document => new EditorDocumentSnapshot(document))
                .ToArray()
        );
    }

    /// <inheritdoc/>
    public IReadOnlyList<EditorDiagnosticSnapshot> GetDiagnostics(
        int offset = 0,
        int count = 100
    ) => CaptureDiagnostics(null, offset, count);

    /// <inheritdoc/>
    public IReadOnlyList<EditorDiagnosticSnapshot> GetDiagnosticsForType(
        Guid typeID,
        int offset = 0,
        int count = 100
    ) {
        if (typeID == Guid.Empty)
        {
            throw new ArgumentException("A diagnostic query requires a stable type identity.", nameof(typeID));
        }
        return CaptureDiagnostics(typeID, offset, count);
    }

    internal void PublishActionDiagnostic(
        string action,
        Diagnostic diagnostic
    ) => m_queryDiagnostics?.Set(ActionDiagnosticSource(action), [diagnostic]);

    internal void ClearActionDiagnostic(string action) => m_queryDiagnostics?.Clear(ActionDiagnosticSource(action));

    private IReadOnlyList<EditorDiagnosticSnapshot> CaptureDiagnostics(
        Guid? typeID,
        int offset,
        int count
    ) {
        EnsureActionOwner();
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        DiagnosticHub diagnostics = m_queryDiagnostics ?? throw new InvalidOperationException("This Editor host has no diagnostic source.");
        return Array.AsReadOnly(
            diagnostics.Capture()
                .SelectMany(static report => report.diagnostics.Select(diagnostic => (report, diagnostic)))
                .Where(entry => typeID is null || entry.diagnostic.origin?.relatedTypeIDs.Contains(typeID.Value) == true)
                .Skip(offset)
                .Take(count)
                .Select(static entry => new EditorDiagnosticSnapshot(entry.report, entry.diagnostic))
                .ToArray()
        );
    }

    private static DiagnosticSource ActionDiagnosticSource(string action) => new($"editor.action/{action}", $"Editor action '{action}'");
}
