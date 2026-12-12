namespace Inno.Editor.Core;

/// <summary>
/// Reports a language problem in the current draft.
/// </summary>
/// <param name="range">
/// The affected source range.
/// </param>
/// <param name="message">
/// The diagnostic text.
/// </param>
/// <param name="isError">
/// Whether this problem is an error.
/// </param>
public sealed record EditorTextDiagnostic(
    EditorTextRange range,
    string message,
    bool isError
);
