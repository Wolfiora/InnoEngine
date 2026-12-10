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
    Comment,
    /// <summary>
    /// A string or character literal.
    /// </summary>
    String,
    /// <summary>
    /// A numeric literal.
    /// </summary>
    Number,
    /// <summary>
    /// A documentation comment.
    /// </summary>
    Documentation,
    /// <summary>
    /// A method declaration name.
    /// </summary>
    Method,
    /// <summary>
    /// A field declaration name.
    /// </summary>
    Field,
    /// <summary>
    /// A brace, bracket, or parenthesis outside comments and literals.
    /// </summary>
    Delimiter,
    /// <summary>
    /// A type name.
    /// </summary>
    Type,
    /// <summary>
    /// A parameter name.
    /// </summary>
    Parameter,
    /// <summary>
    /// A local variable name.
    /// </summary>
    Local
}
