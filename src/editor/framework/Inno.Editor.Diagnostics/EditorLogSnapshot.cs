using System;
using System.Linq;
using Inno.Core.Logging;

namespace Inno.Editor.Diagnostics;

/// <summary>
/// Describes one retained Console entry, including its stack trace and source location.
/// </summary>
/// <param name="sequence">
/// The monotonically increasing cursor of the entry.
/// </param>
/// <param name="kind">
/// Whether the entry is a log or a published diagnostic.
/// </param>
/// <param name="level">
/// The severity of the entry.
/// </param>
/// <param name="source">
/// The display name of the producing source.
/// </param>
/// <param name="code">
/// The diagnostic code, or an empty string for logs.
/// </param>
/// <param name="message">
/// The entry message.
/// </param>
/// <param name="time">
/// The time the entry was received.
/// </param>
/// <param name="file">
/// The source file, or an empty string.
/// </param>
/// <param name="line">
/// The one-based source line, or zero.
/// </param>
/// <param name="stackTrace">
/// The captured stack trace, or an empty string.
/// </param>
/// <param name="session">
/// The producing log session.
/// </param>
public sealed record EditorLogSnapshot(
    long sequence,
    EditorConsoleEntryKind kind,
    LogLevel level,
    string source,
    string code,
    string message,
    DateTime time,
    string file,
    int line,
    string stackTrace,
    string session
) {
    /// <summary>
    /// Selects the retained entries that match a filter, in sequence order.
    /// </summary>
    /// <param name="snapshot">
    /// The Console snapshot to read.
    /// </param>
    /// <param name="filter">
    /// The cursor and minimum level.
    /// </param>
    /// <returns>
    /// The matching entries.
    /// </returns>
    public static EditorLogSnapshot[] Select(
        EditorConsoleSnapshot snapshot,
        EditorLogFilter filter
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(filter);
        return snapshot.occurrences
            .Where(occurrence => occurrence.sequence > filter.afterSequence && occurrence.level >= filter.minimumLevel)
            .OrderBy(static occurrence => occurrence.sequence)
            .Select(Capture)
            .ToArray();
    }

    internal static EditorLogSnapshot Capture(EditorConsoleOccurrence occurrence)
        => new(
            occurrence.sequence,
            occurrence.kind,
            occurrence.level,
            occurrence.source,
            occurrence.code,
            occurrence.message,
            occurrence.time,
            occurrence.file,
            occurrence.line,
            occurrence.stackTrace,
            occurrence.sessionID.ToString()
        );
}
