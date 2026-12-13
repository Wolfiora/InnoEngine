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
);
