using System;
using Inno.Core.Diagnostics;

namespace Inno.Editor.Interactions;

/// <summary>
/// Associates one immutable diagnostic with its producer without retaining a sink or plugin instance.
/// </summary>
public sealed class EditorDiagnosticSnapshot
{
    internal EditorDiagnosticSnapshot(
        DiagnosticReport report,
        Diagnostic diagnostic
    ) {
        this.sourceID = report.source.id;
        this.sourceName = report.source.displayName;
        this.publishedAt = report.publishedAt;
        this.diagnostic = diagnostic;
    }

    /// <summary>
    /// Gets the stable identity of the diagnostic producer.
    /// </summary>
    public string sourceID { get; }

    /// <summary>
    /// Gets the producer display name.
    /// </summary>
    public string sourceName { get; }

    /// <summary>
    /// Gets the original publication timestamp.
    /// </summary>
    public DateTime publishedAt { get; }

    /// <summary>
    /// Gets the same neutral diagnostic value published by its owner.
    /// </summary>
    public Diagnostic diagnostic { get; }
}
