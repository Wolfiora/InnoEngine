using System;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class CodeDiagnosticMarks(
    Func<EditorTextAnalysis?> analysis,
    Func<string, IBrush?> brush
) : IBackgroundRenderer
{
    /// <inheritdoc/>
    public KnownLayer Layer => KnownLayer.Selection;

    /// <inheritdoc/>
    public void Draw(
        TextView textView,
        DrawingContext drawingContext
    ) {
        if (!textView.VisualLinesValid || analysis() is not { } current)
        {
            return;
        }
        foreach (EditorTextDiagnostic diagnostic in current.diagnostics)
        {
            int end = textView.Document.TextLength;
            if (diagnostic.range.offset < 0 || end == 0
                || brush(diagnostic.isError ? "EditorCodeError" : "EditorCodeWarning") is not { } foreground
            ) {
                continue;
            }
            int start = Math.Min(end - 1, diagnostic.range.offset);
            int length = Math.Clamp(diagnostic.range.length, 1, end - start);
            var pen = new Pen(foreground, 1);
            foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new SimpleSegment(start, length)))
            {
                double baseline = rect.Bottom - 1;
                var last = new Point(rect.Left, baseline);
                for (double x = rect.Left + 2; x < rect.Right; x += 2)
                {
                    var next = new Point(x, last.Y == baseline ? baseline - 2 : baseline);
                    drawingContext.DrawLine(pen, last, next);
                    last = next;
                }
            }
        }
    }
}
