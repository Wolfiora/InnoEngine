using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reads and appends the bounded, cursor-ordered Editor event journal.
/// </summary>
public interface IEditorEvents
{
    /// <summary>
    /// Gets the cursor of the most recently recorded event, or zero.
    /// </summary>
    long latestCursor { get; }

    /// <summary>
    /// Reads retained events recorded after a cursor.
    /// </summary>
    /// <param name="after">
    /// The last cursor already observed; zero reads from the oldest retained event.
    /// </param>
    /// <param name="kinds">
    /// The event families to return; empty returns every family.
    /// </param>
    /// <param name="count">
    /// The maximum number of events to return, from one through one thousand.
    /// </param>
    /// <returns>
    /// The matching events, the next cursor and whether older events were discarded.
    /// </returns>
    EditorEventPage Read(
        long after,
        IReadOnlyCollection<string> kinds,
        int count
    );

    /// <summary>
    /// Records one event for features and extensions that report asynchronous state.
    /// </summary>
    /// <param name="kind">
    /// The event family.
    /// </param>
    /// <param name="name">
    /// The subject of the event.
    /// </param>
    /// <param name="status">
    /// The outcome or state of the event.
    /// </param>
    /// <param name="values">
    /// Optional additional named values.
    /// </param>
    /// <returns>
    /// The cursor of the recorded event.
    /// </returns>
    long Append(
        string kind,
        string name,
        string status,
        IReadOnlyDictionary<string, string>? values = null
    );
}
