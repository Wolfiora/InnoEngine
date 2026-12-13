using System;

namespace Inno.Core.Diagnostics;

/// <summary>
/// Represents one current issue reported by a compiler, importer, validator, or other diagnostic producer.
/// </summary>
public sealed class Diagnostic
{
    /// <summary>
    /// Creates a severity-tagged diagnostic with an optional source location.
    /// </summary>
    /// <param name="severity">
    /// The importance of this diagnostic.
    /// </param>
    /// <param name="code">
    /// A producer-defined code, or null for a diagnostic without a code.
    /// </param>
    /// <param name="message">
    /// The diagnostic text.
    /// </param>
    /// <param name="location">
    /// An optional location in the originating source.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The diagnostic text is null.
    /// </exception>
    public Diagnostic(
        DiagnosticSeverity severity,
        string? code,
        string message,
        DiagnosticLocation? location = null
    ) {
        ArgumentNullException.ThrowIfNull(message);
        this.severity = severity;
        this.code = code ?? string.Empty;
        this.message = message;
        this.location = location;
    }

    /// <summary>
    /// Creates a neutral diagnostic while keeping protocol, object and file identities distinct.
    /// </summary>
    /// <param name="code">
    /// The stable issue code within its producer.
    /// </param>
    /// <param name="message">
    /// The actionable human-readable message.
    /// </param>
    /// <param name="severity">
    /// The common engine impact classification.
    /// </param>
    /// <param name="semanticID">
    /// An optional extension or protocol identifier, never interpreted as a file path.
    /// </param>
    /// <param name="objectID">
    /// An optional persistent object identity, never a runtime handle.
    /// </param>
    /// <param name="location">
    /// An optional actual source file location.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The code is empty or an object identity is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The message is null.
    /// </exception>
    public Diagnostic(
        string code,
        string message,
        DiagnosticSeverity severity,
        string? semanticID = null,
        Guid? objectID = null,
        DiagnosticLocation? location = null
    ) : this(severity, code, message, location)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        if (objectID == Guid.Empty)
        {
            throw new ArgumentException("A diagnostic object identity cannot be empty.", nameof(objectID));
        }
        this.semanticID = semanticID;
        this.objectID = objectID;
    }

    /// <summary>
    /// Gets this publication's identity, shared by every consumer of the same diagnostic snapshot.
    /// </summary>
    public Guid id { get; init; } = Guid.NewGuid();

    /// <summary>
    /// Gets the optional copied candidate identity; it never retains plugin code or an exception.
    /// </summary>
    public DiagnosticOrigin? origin { get; init; }

    /// <summary>
    /// Gets the related protocol identifier without treating it as a source file.
    /// </summary>
    public string? semanticID { get; }

    /// <summary>
    /// Gets the related persistent object identity, or null for a non-object issue.
    /// </summary>
    public Guid? objectID { get; }

    /// <summary>
    /// Gets the diagnostic severity.
    /// </summary>
    public DiagnosticSeverity severity { get; }

    /// <summary>
    /// Gets the stable producer-defined code, or an empty string when unavailable.
    /// </summary>
    public string code { get; }

    /// <summary>
    /// Gets the human-readable diagnostic message.
    /// </summary>
    public string message { get; }

    /// <summary>
    /// Gets the related source location, or <see langword="null"/> when unavailable.
    /// </summary>
    public DiagnosticLocation? location { get; }
}
