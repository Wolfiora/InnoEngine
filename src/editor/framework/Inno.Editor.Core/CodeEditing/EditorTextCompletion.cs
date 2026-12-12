using System.Collections.Generic;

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
/// The range used for filtering and, for a single replacement, the range to replace.
/// </param>
/// <param name="replacement">
/// The text inserted into the requested revision for a single replacement.
/// </param>
public sealed record EditorTextCompletion(
    string label,
    string description,
    EditorTextRange range,
    string replacement
) {
    /// <summary>
    /// Gets the optional replacements to apply together. Ranges refer to the original text revision and must not overlap.
    /// </summary>
    public IReadOnlyList<EditorTextEdit> edits { get; init; } = [];

    /// <summary>
    /// Gets the optional selection in the resulting text. A zero-length range positions only the caret.
    /// </summary>
    public EditorTextRange? selection { get; init; }
}
