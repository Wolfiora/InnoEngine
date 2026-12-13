using System;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class CodeSyntaxColors(Func<string, IBrush?> brush) : DocumentColorizingTransformer
{
    private readonly EditorTextStyles m_editorTextStyles = new();
    internal EditorTextAnalysis? analysis { get; set; }
    internal (int first, int second)? matchingBraces { get; set; }

    /// <inheritdoc/>
    protected override void ColorizeLine(DocumentLine line)
    {
        if (analysis is null) return;

        foreach (EditorTextSpan span in analysis.spans)
        {
            IBrush? foreground = null;
            string? key = span.style.ResolveKey(style =>
            {
                foreground = brush("CodeSyntax." + style);
                return foreground is not null;
            });
            foreground ??= brush("EditorCodeForeground");
            if (foreground is not null)
            {
                ColorRange(line, span.range, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(foreground);
                    if (key == m_editorTextStyles.documentationStyle.key)
                    {
                        Typeface typeface = element.TextRunProperties.Typeface;
                        element.TextRunProperties.SetTypeface(new Typeface(typeface.FontFamily, FontStyle.Italic, typeface.Weight));
                    }
                });
            }
        }
        if (matchingBraces is { } braces && brush("EditorCodeBrace") is { } background)
        {
            ColorRange(line, new EditorTextRange(braces.first, 1), element => element.BackgroundBrush = background);
            ColorRange(line, new EditorTextRange(braces.second, 1), element => element.BackgroundBrush = background);
        }
    }

    private void ColorRange(
        DocumentLine line,
        EditorTextRange range,
        Action<VisualLineElement> change
    ) {
        int start = Math.Max(range.offset, line.Offset);
        int end = (int)Math.Min((long)range.offset + range.length, line.EndOffset);
        if (start < end)
        {
            ChangeLinePart(start, end, change);
        }
    }
}
