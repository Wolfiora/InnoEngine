namespace Inno.Editor.Core;

/// <summary>
/// Identifies shared syntax highlighting roles independently of the theme.
/// </summary>
public enum EditorTextStyle
{
    /// <summary>
    /// A reserved language keyword.
    /// </summary>
    Keyword,
    /// <summary>
    /// A literal value.
    /// </summary>
    Literal,
    /// <summary>
    /// A source comment.
    /// </summary>
    Comment
}
