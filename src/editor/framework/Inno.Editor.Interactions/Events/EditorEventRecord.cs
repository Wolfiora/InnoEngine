using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one retained Editor event in the cursor-ordered journal.
/// </summary>
/// <param name="cursor">
/// The monotonically increasing journal cursor.
/// </param>
/// <param name="kind">
/// The event family, such as <see cref="EditorEventKinds.C_ACTION"/>.
/// </param>
/// <param name="utcTime">
/// The UTC time the event was recorded.
/// </param>
/// <param name="name">
/// The action, state or other subject the event reports.
/// </param>
/// <param name="status">
/// The outcome or state reported by the event.
/// </param>
/// <param name="values">
/// Additional named string values.
/// </param>
public sealed record EditorEventRecord(
    long cursor,
    string kind,
    DateTime utcTime,
    string name,
    string status,
    IReadOnlyDictionary<string, string> values
);
