using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorColorSurface(InspectorColorSurfaceKind kind) : Control
{
    private static readonly IPen BORDER = new Pen(new SolidColorBrush(Color.FromRgb(91, 94, 101)));
    private static readonly IPen HANDLE_EDGE = new Pen(Brushes.Black, 3);
    private static readonly IPen HANDLE = new Pen(Brushes.White);
    private static readonly RelativePoint TOP = new(0, 0, RelativeUnit.Relative);
    private static readonly RelativePoint RIGHT = new(1, 0, RelativeUnit.Relative);
    private static readonly RelativePoint BOTTOM = new(0, 1, RelativeUnit.Relative);
    private static readonly IBrush CHECK_LIGHT = new SolidColorBrush(Color.FromRgb(140, 140, 140));
    private static readonly IBrush CHECK_DARK = new SolidColorBrush(Color.FromRgb(95, 95, 95));

    private static readonly LinearGradientBrush HUE = new()
    {
        StartPoint = TOP,
        EndPoint = RIGHT,
        GradientStops =
        [
            new GradientStop(Colors.Red, 0),
            new GradientStop(Colors.Yellow, 1d / 6),
            new GradientStop(Colors.Lime, 2d / 6),
            new GradientStop(Colors.Cyan, 3d / 6),
            new GradientStop(Colors.Blue, 4d / 6),
            new GradientStop(Colors.Magenta, 5d / 6),
            new GradientStop(Colors.Red, 1)
        ]
    };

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
                    context.FillRectangle(Gradient(Colors.White, tint, RIGHT), rect);
                    context.FillRectangle(Gradient(Color.FromArgb(0, 0, 0, 0), Colors.Black, BOTTOM), rect);
                    handle = new Point(rect.Width * m_color.S, rect.Height * (1 - m_color.V));
                    break;
                case InspectorColorSurfaceKind.Hue:
                    context.FillRectangle(HUE, rect);
                    handle = new Point(rect.Width * m_color.H / 360, rect.Height / 2);
                    break;
                case InspectorColorSurfaceKind.Alpha:
                    DrawChecks(context, rect);
                    context.FillRectangle(
                        Gradient(Color.FromArgb(0, rgb.R, rgb.G, rgb.B), Color.FromRgb(rgb.R, rgb.G, rgb.B), RIGHT),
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
        context.DrawRectangle(null, BORDER, rect.Deflate(0.5), radius, radius);
        if (sampled is not null && rect.Width >= 12 && rect.Height >= 12)
        {
            handle = new Point(Math.Clamp(handle.X, 5, rect.Width - 5), Math.Clamp(handle.Y, 5, rect.Height - 5));
            context.DrawEllipse(null, HANDLE_EDGE, handle, 4, 4);
            context.DrawEllipse(null, HANDLE, handle, 4, 4);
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

    private static LinearGradientBrush Gradient(
        Color left,
        Color right,
        RelativePoint end
    ) => new() { StartPoint = TOP, EndPoint = end, GradientStops = [new GradientStop(left, 0), new GradientStop(right, 1)] };

    private static void DrawChecks(
        DrawingContext context,
        Rect rect
    ) {
        const int CELL = 5;
        context.FillRectangle(CHECK_DARK, rect);
        for (int y = 0; y < rect.Height; y += CELL)
        {
            for (int x = y / CELL % 2 * CELL; x < rect.Width; x += 2 * CELL)
            {
                context.FillRectangle(CHECK_LIGHT, new Rect(x, y, CELL, CELL));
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
