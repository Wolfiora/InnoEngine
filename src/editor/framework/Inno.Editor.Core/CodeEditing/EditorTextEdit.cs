namespace Inno.Editor.Core;

/// <summary>
/// Describes one replacement in an immutable text revision.
/// </summary>
/// <param name="range">
/// The source range to replace.
/// </param>
/// <param name="replacement">
/// The text to insert.
/// </param>
public readonly record struct EditorTextEdit(
    EditorTextRange range,
    string replacement
);
