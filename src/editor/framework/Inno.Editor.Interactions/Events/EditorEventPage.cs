using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one page of journal events read after a cursor.
/// </summary>
/// <param name="events">
/// The matching events in cursor order.
/// </param>
/// <param name="nextCursor">
/// The cursor to pass to the next read.
/// </param>
/// <param name="gap">
/// Whether events after the requested cursor were discarded before this read.
/// </param>
public sealed record EditorEventPage(
    IReadOnlyList<EditorEventRecord> events,
    long nextCursor,
    bool gap
);
