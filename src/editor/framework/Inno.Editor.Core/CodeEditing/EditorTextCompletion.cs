namespace Inno.Editor.Core;

/// <summary>
/// Describes a position-specific completion suggestion and its source edit.
/// </summary>
/// <param name="label">
/// The displayed suggestion.
/// </param>
/// <param name="description">
/// The signature and documentation shown with the suggestion.
/// </param>
/// <param name="range">
/// The range to replace in the requested revision.
/// </param>
/// <param name="replacement">
/// The text inserted into the requested revision.
/// </param>
public sealed record EditorTextCompletion(
    string label,
    string description,
    EditorTextRange range,
    string replacement
);
