using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorColorSurface(
    InspectorColorSurfaceKind kind,
    InspectorColorPalette palette
) : Control
{
    private HsvColor m_color;

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        var rounded = new RoundedRect(rect, radius);
        Point handle = default;
        Color rgb = m_color.ToRgb();
        using (context.PushClip(rounded))
        {
            switch (kind)
            {
                case InspectorColorSurfaceKind.Spectrum:
                    Color tint = HsvColor.ToRgb(m_color.H, 1, 1, 1);
                    context.FillRectangle(Gradient(Colors.White, tint, palette.right), rect);
                    context.FillRectangle(Gradient(Color.FromArgb(0, 0, 0, 0), Colors.Black, palette.bottom), rect);
                    handle = new Point(rect.Width * m_color.S, rect.Height * (1 - m_color.V));
                    break;
                case InspectorColorSurfaceKind.Hue:
                    context.FillRectangle(palette.hue, rect);
                    handle = new Point(rect.Width * m_color.H / 360, rect.Height / 2);
                    break;
                case InspectorColorSurfaceKind.Alpha:
                    DrawChecks(context, rect);
                    context.FillRectangle(
                        Gradient(Color.FromArgb(0, rgb.R, rgb.G, rgb.B), Color.FromRgb(rgb.R, rgb.G, rgb.B), palette.right),
                        rect
                    );
                    handle = new Point(rect.Width * m_color.A, rect.Height / 2);
                    break;
                default:
                    if (rgb.A != byte.MaxValue)
                    {
                        DrawChecks(context, rect);
                    }
                    context.FillRectangle(new SolidColorBrush(rgb), rect);
                    break;
            }
        }
        context.DrawRectangle(null, palette.border, rect.Deflate(0.5), radius, radius);
        if (sampled is not null && rect.Width >= 12 && rect.Height >= 12)
        {
            handle = new Point(Math.Clamp(handle.X, 5, rect.Width - 5), Math.Clamp(handle.Y, 5, rect.Height - 5));
            context.DrawEllipse(null, palette.handleEdge, handle, 4, 4);
            context.DrawEllipse(null, palette.handle, handle, 4, 4);
        }
    }

    internal Action<double, double>? sampled { get; init; }
    internal double radius { get; init; } = 3;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        if (sampled is not null && args.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            args.Pointer.Capture(this);
            Sample(args);
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs args)
    {
        if (args.Pointer.Captured == this)
        {
            Sample(args);
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs args)
    {
        if (args.Pointer.Captured == this)
        {
            Sample(args);
            args.Pointer.Capture(null);
        }
    }

    internal void SetColor(HsvColor color)
    {
        m_color = color;
        InvalidateVisual();
    }

    private void Sample(PointerEventArgs args)
    {
        Point point = args.GetPosition(this);
        sampled?.Invoke(Math.Clamp(point.X / Bounds.Width, 0, 1), Math.Clamp(point.Y / Bounds.Height, 0, 1));
        args.Handled = true;
    }

    private LinearGradientBrush Gradient(
        Color left,
        Color right,
        RelativePoint end
    ) => new() { StartPoint = palette.top, EndPoint = end, GradientStops = [new GradientStop(left, 0), new GradientStop(right, 1)] };

    private void DrawChecks(
        DrawingContext context,
        Rect rect
    ) {
        const int CELL = 5;
        context.FillRectangle(palette.checkDark, rect);
        for (int y = 0; y < rect.Height; y += CELL)
        {
            for (int x = y / CELL % 2 * CELL; x < rect.Width; x += 2 * CELL)
            {
                context.FillRectangle(palette.checkLight, new Rect(x, y, CELL, CELL));
            }
        }
    }
}

internal enum InspectorColorSurfaceKind
{
    Preview,
    Spectrum,
    Hue,
    Alpha
}
