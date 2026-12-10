using System;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class CodeSyntaxColors(Func<string, IBrush?> brush) : DocumentColorizingTransformer
{
    internal EditorTextAnalysis? analysis { get; set; }
    internal (int first, int second)? matchingBraces { get; set; }

    /// <inheritdoc/>
    protected override void ColorizeLine(DocumentLine line)
    {
        if (analysis is null) return;

        foreach (EditorTextSpan span in analysis.spans)
        {
            string? key = span.style switch
            {
                EditorTextStyle.Keyword => "EditorCodeKeyword",
                EditorTextStyle.Literal or EditorTextStyle.String => "EditorCodeString",
                EditorTextStyle.Number => "EditorCodeNumber",
                EditorTextStyle.Documentation => "EditorCodeDocumentation",
                EditorTextStyle.Method => "EditorCodeMethod",
                EditorTextStyle.Field => "EditorCodeField",
                EditorTextStyle.Type => "EditorCodeType",
                EditorTextStyle.Parameter => "EditorCodeParameter",
                EditorTextStyle.Local => "EditorCodeLocal",
                EditorTextStyle.Delimiter => null,
                _ => "EditorCodeComment"
            };
            if (key is not null && brush(key) is { } foreground)
            {
                ColorRange(line, span.range, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(foreground);
                    if (span.style == EditorTextStyle.Documentation)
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
