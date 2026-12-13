using System;

namespace Inno.Editor.Core;

/// <summary>
/// Provides the immutable syntax palette owned by a language provider or presentation.
/// </summary>
public sealed class EditorTextStyles
{
    /// <summary>
    /// Creates immutable language roles with the string role as the literal fallback.
    /// </summary>
    public EditorTextStyles()
    {
        this.literalStyle = new EditorTextStyle("literal", stringStyle);
    }

    /// <summary>
    /// Gets the style for a reserved language keyword.
    /// </summary>
    public EditorTextStyle keywordStyle { get; } = new("keyword");

    /// <summary>
    /// Gets the style for a source comment.
    /// </summary>
    public EditorTextStyle commentStyle { get; } = new("comment");

    /// <summary>
    /// Gets the style for a string or character literal.
    /// </summary>
    public EditorTextStyle stringStyle { get; } = new("string");

    /// <summary>
    /// Gets the style for a literal value.
    /// </summary>
    public EditorTextStyle literalStyle { get; }

    /// <summary>
    /// Gets the style for a numeric literal.
    /// </summary>
    public EditorTextStyle numberStyle { get; } = new("number");

    /// <summary>
    /// Gets the style for a documentation comment.
    /// </summary>
    public EditorTextStyle documentationStyle { get; } = new("documentation");

    /// <summary>
    /// Gets the style for a method declaration name.
    /// </summary>
    public EditorTextStyle methodStyle { get; } = new("method");

    /// <summary>
    /// Gets the style for a field declaration name.
    /// </summary>
    public EditorTextStyle fieldStyle { get; } = new("field");

    /// <summary>
    /// Gets the style for a brace, bracket, or parenthesis outside comments and literals.
    /// </summary>
    public EditorTextStyle delimiterStyle { get; } = new("delimiter");

    /// <summary>
    /// Gets the style for a type name.
    /// </summary>
    public EditorTextStyle typeStyle { get; } = new("type");

    /// <summary>
    /// Gets the style for a parameter name.
    /// </summary>
    public EditorTextStyle parameterStyle { get; } = new("parameter");

    /// <summary>
    /// Gets the style for a local variable name.
    /// </summary>
    public EditorTextStyle localStyle { get; } = new("local");
}
