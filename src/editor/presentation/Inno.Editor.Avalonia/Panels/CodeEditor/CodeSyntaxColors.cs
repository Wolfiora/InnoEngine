using System;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class CodeSyntaxColors(Func<string, IBrush?> brush) : DocumentColorizingTransformer
{
    internal EditorTextAnalysis? analysis { get; set; }

    /// <inheritdoc/>
    protected override void ColorizeLine(DocumentLine line)
    {
        if (analysis is null) return;

        foreach (EditorTextSpan span in analysis.spans)
        {
            string key = span.style switch
            {
                EditorTextStyle.Keyword => "EditorGraphVectorBrush",
                EditorTextStyle.Literal => "EditorGraphTextureBrush",
                _ => "EditorConsoleInfoBrush"
            };
            if (brush(key) is { } foreground)
            {
                ColorRange(line, span.range, element => element.TextRunProperties.SetForegroundBrush(foreground));
            }
        }
        foreach (EditorTextDiagnostic diagnostic in analysis.diagnostics)
        {
            string key = diagnostic.isError ? "EditorErrorBrush" : "EditorConsoleWarningBrush";
            if (diagnostic.range.offset >= 0 && brush(key) is { } foreground)
            {
                ColorRange(
                    line,
                    diagnostic.range with { length = Math.Max(1, diagnostic.range.length) },
                    element =>
                    {
                        element.TextRunProperties.SetForegroundBrush(foreground);
                        element.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
                    }
                );
            }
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
