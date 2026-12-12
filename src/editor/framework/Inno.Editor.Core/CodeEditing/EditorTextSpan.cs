namespace Inno.Editor.Core;

/// <summary>
/// Assigns a highlighting role to source text.
/// </summary>
/// <param name="range">
/// The text range.
/// </param>
/// <param name="style">
/// The semantic color role.
/// </param>
public sealed record EditorTextSpan(
    EditorTextRange range,
    EditorTextStyle style
);
