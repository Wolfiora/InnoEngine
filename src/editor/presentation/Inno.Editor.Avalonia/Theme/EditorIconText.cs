using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Centers a single-line caption against the icon font's fixed, centered cell.
/// </summary>
internal sealed class EditorIconText : TextBlock
{
    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(TextBlock);

    /// <inheritdoc/>
    protected override void RenderTextLayout(
        DrawingContext context,
        Point origin
    ) {
        if (TextLayout.TextLines is [var line] && line.Extent > 0)
        {
            // OverhangAfter is signed relative to the line bottom. Reuse the shaped
            // caption without shifting the icon by its asymmetric ink bounds.
            double inkCenter = line.Height + line.OverhangAfter - line.Extent / 2;
            double contentCenter = (Bounds.Height + Padding.Top - Padding.Bottom) / 2;
            origin = new Point(origin.X, contentCenter - inkCenter);
        }
        base.RenderTextLayout(context, origin);
    }
}
