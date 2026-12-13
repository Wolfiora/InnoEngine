using System;
using System.Linq;
using Inno.Core.Logging;

namespace Inno.Editor.Diagnostics;

/// <summary>
/// Selects ordered, independently owned log snapshots from a console capture.
/// </summary>
public sealed class EditorLogReader
{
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
    public EditorLogSnapshot[] Select(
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

    internal EditorLogSnapshot Capture(EditorConsoleOccurrence occurrence)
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
