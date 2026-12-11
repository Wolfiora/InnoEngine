using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Inno.Animation;

namespace Inno.Editor.Avalonia;

internal sealed class AnimationCurveEditor : Control
{
    private const double PADDING = 12;
    private const double HANDLE_RADIUS = 4;
    private AnimationBezierCurve m_curve;
    private IPointer? m_pointer;
    private bool m_dragFirst;

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        Rect area = Plot;
        var start = new Point(area.X, area.Bottom);
        var end = new Point(area.Right, area.Y);
        Point first = PlotPoint(curve.x1, curve.y1);
        Point second = PlotPoint(curve.x2, curve.y2);
        IBrush background = Brush("EditorCanvasBrush", Brushes.Black);
        IBrush foreground = Brush("EditorTextBrush", Brushes.White);
        IBrush accent = Brush("EditorFocusBrush", Brushes.DodgerBlue);
        var guides = new Pen(foreground, 1, DashStyle.Dash);
        context.FillRectangle(background, new Rect(Bounds.Size));
        context.DrawLine(guides, start, end);
        context.DrawLine(guides, start, first);
        context.DrawLine(guides, end, second);
        var geometry = new StreamGeometry();
        using (StreamGeometryContext path = geometry.Open())
        {
            path.BeginFigure(start, false);
            path.CubicBezierTo(first, second, end);
            path.EndFigure(false);
        }
        var outline = new Pen(accent, 2);
        context.DrawGeometry(null, outline, geometry);
        context.DrawEllipse(background, outline, first, HANDLE_RADIUS, HANDLE_RADIUS);
        context.DrawEllipse(background, outline, second, HANDLE_RADIUS, HANDLE_RADIUS);
    }

    internal AnimationBezierCurve curve
    {
        get => m_curve;
        set
        {
            m_curve = value;
            InvalidateVisual();
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || m_pointer is not null)
        {
            return;
        }
        Point position = e.GetPosition(this);
        Point firstPoint = PlotPoint(curve.x1, curve.y1);
        Point secondPoint = PlotPoint(curve.x2, curve.y2);
        double first = double.Hypot(position.X - firstPoint.X, position.Y - firstPoint.Y);
        double second = double.Hypot(position.X - secondPoint.X, position.Y - secondPoint.Y);
        if (Math.Min(first, second) > 12d)
        {
            return;
        }
        m_dragFirst = first < second || first == second && position.X <= firstPoint.X;
        m_pointer = e.Pointer;
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (m_pointer != e.Pointer)
        {
            return;
        }
        Point point = e.GetPosition(this);
        Rect area = Plot;
        float x = (float)Math.Clamp((point.X - area.X) / area.Width, 0d, 1d);
        float y = (float)Math.Clamp((area.Bottom - point.Y) / area.Height, 0d, 1d);
        curve = m_dragFirst ? curve with { x1 = x, y1 = y } : curve with { x2 = x, y2 = y };
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (m_pointer == e.Pointer && e.InitialPressMouseButton == MouseButton.Left)
        {
            m_pointer = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        m_pointer = null;
    }

    private Rect Plot
        => new(PADDING, PADDING, Math.Max(1d, Bounds.Width - 2d * PADDING), Math.Max(1d, Bounds.Height - 2d * PADDING));

    private Point PlotPoint(
        float x,
        float y
    ) {
        Rect area = Plot;
        return new Point(area.X + x * area.Width, area.Bottom - y * area.Height);
    }

    private IBrush Brush(
        string key,
        IBrush fallback
    ) => this.TryFindResource(key, out object? value) && value is IBrush brush ? brush : fallback;
}
