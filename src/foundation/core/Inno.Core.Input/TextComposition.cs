using System;

namespace Inno.Core.Input;

/// <summary>
/// Immutable, uncommitted input-method text. Selection offsets count UTF-16 code units.
/// A null composition in an input snapshot means that no composition is active.
/// </summary>
public sealed record TextComposition
{
    /// <summary>
    /// Creates an owned composition value without retaining a platform buffer.
    /// </summary>
    /// <param name="text">
    /// Nonempty uncommitted text.
    /// </param>
    /// <param name="selectionStart">
    /// Selection start, or -1 when the input method does not expose it.
    /// </param>
    /// <param name="selectionLength">
    /// Selected UTF-16 length; zero when selection is unknown.
    /// </param>
    public TextComposition(
        string text,
        int selectionStart = -1,
        int selectionLength = 0
    ) {
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (selectionStart < -1 || selectionStart > text.Length
            || selectionLength < 0 || selectionLength > text.Length - Math.Max(selectionStart, 0)
            || selectionStart == -1 && selectionLength != 0
            || SplitsSurrogate(text, selectionStart)
            || selectionStart >= 0 && SplitsSurrogate(text, selectionStart + selectionLength)
        ) {
            throw new ArgumentOutOfRangeException(nameof(selectionStart), "Composition selection must address complete UTF-16 characters.");
        }
        this.text = text;
        this.selectionStart = selectionStart;
        this.selectionLength = selectionLength;
    }

    /// <summary>
    /// Gets the uncommitted Unicode text.
    /// </summary>
    public string text { get; }

    /// <summary>
    /// Gets the UTF-16 selection start, or -1 when unknown.
    /// </summary>
    public int selectionStart { get; }

    /// <summary>
    /// Gets the UTF-16 selection length.
    /// </summary>
    public int selectionLength { get; }

    private static bool SplitsSurrogate(
        string text,
        int offset
    ) => offset > 0 && offset < text.Length && char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]);
}
