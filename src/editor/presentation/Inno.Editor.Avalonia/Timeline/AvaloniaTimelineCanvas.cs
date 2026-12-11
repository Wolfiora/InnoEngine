using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaTimelineCanvas(
    int frameCount,
    IReadOnlyList<EditorTimelineKey> keys
) : Control
{
    private const double INSET = 16;
    private const double RULER_HEIGHT = 25;
    private const double KEY_DRAG_THRESHOLD = 4;

    private readonly EditorTimelineKey[] m_keys = keys
        .Where(key => key.frame >= 0 && key.frame < frameCount)
        .OrderBy(static key => key.frame)
        .ToArray();

    private readonly int m_lastFrame = frameCount - 1;
    private IPointer? m_pointer;
    private bool m_showSpans;
    private int m_frame;
    private Guid m_selectedKey;
    private EditorTimelineKey? m_dragKey;
    private double m_pressX;
    private int m_dragFrame;
    private bool m_dragging;

    /// <inheritdoc/>
    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 2 * INSET || Bounds.Height <= RULER_HEIGHT)
        {
            return;
        }

        IBrush surface = Brush("EditorCanvasBrush", Brushes.DimGray);
        IBrush grid = Brush("EditorCanvasGridBrush", Brushes.Gray);
        IBrush text = Brush("EditorSecondaryTextBrush", Brushes.White);
        IBrush keyBrush = Brush("EditorSecondaryTextBrush", Brushes.LightGray);
        IBrush accent = Brush("EditorFocusBrush", Brushes.CornflowerBlue);
        context.FillRectangle(surface, new Rect(Bounds.Size));
        using IDisposable clipping = context.PushClip(new Rect(Bounds.Size));
        DrawRuler(context, new Pen(grid), text);
        if (m_showSpans)
        {
            DrawSpans(context, keyBrush);
        }
        else
        {
            DrawKeys(context, keyBrush, accent);
        }

        double playhead = Position(m_dragging ? m_dragFrame : m_frame);
        context.DrawLine(new Pen(accent), new Point(playhead, 0), new Point(playhead, Bounds.Height));
        context.FillRectangle(accent, new Rect(playhead - 3, 0, 7, 4));
    }

    internal bool showSpans
    {
        get => m_showSpans;
        set
        {
            CancelGesture();
            m_showSpans = value;
            InvalidateVisual();
        }
    }

    internal event Action<int>? scrubbed;
    internal event Action<Guid>? selected;
    internal event Action<Guid, int>? moveRequested;
    internal event Action? deleteRequested;
    internal event Action? addRequested;

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        if (m_pointer is not null || !args.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || Bounds.Width <= 2 * INSET
        ) {
            return;
        }

        _ = Focus();
        Point point = args.GetPosition(this);
        m_pressX = point.X;
        m_pointer = args.Pointer;
        m_pointer.Capture(this);
        if (!m_showSpans && point.Y >= RULER_HEIGHT && Math.Abs(point.Y - KeyCenterY()) <= 10)
        {
            m_dragKey = PickKey(point.X);
        }

        if (m_dragKey is { } chosen)
        {
            m_dragFrame = chosen.frame;
            selected?.Invoke(chosen.id);
        }
        else
        {
            scrubbed?.Invoke(FrameAt(point.X));
        }
        args.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnPointerMoved(PointerEventArgs args)
    {
        base.OnPointerMoved(args);
        if (args.Pointer == m_pointer)
        {
            UpdateGesture(args.GetPosition(this).X);
            args.Handled = true;
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerReleased(PointerReleasedEventArgs args)
    {
        base.OnPointerReleased(args);
        if (args.Pointer == m_pointer)
        {
            UpdateGesture(args.GetPosition(this).X);
            EditorTimelineKey? key = m_dragKey;
            bool commit = m_dragging;
            int destination = m_dragFrame;
            CancelGesture();
            if (commit && key is { } dragged && destination != dragged.frame)
            {
                moveRequested?.Invoke(dragged.id, destination);
            }
            args.Handled = true;
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs args)
    {
        base.OnPointerCaptureLost(args);
        if (args.Pointer == m_pointer)
        {
            CancelGesture();
        }
    }

    /// <inheritdoc/>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs args)
    {
        CancelGesture();
        base.OnDetachedFromVisualTree(args);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (args.Key == Key.Escape && m_pointer is not null)
        {
            CancelGesture();
        }
        else if (m_pointer is null && args.Key is Key.Delete or Key.Back && m_selectedKey != Guid.Empty)
        {
            deleteRequested?.Invoke();
        }
        else if (m_pointer is null && args.Key == Key.K)
        {
            addRequested?.Invoke();
        }
        else
        {
            return;
        }
        args.Handled = true;
    }

    internal void SetCursor(
        int frame,
        Guid key
    ) {
        int boundedFrame = Math.Clamp(frame, 0, m_lastFrame);
        if (m_frame != boundedFrame || m_selectedKey != key)
        {
            m_frame = boundedFrame;
            m_selectedKey = key;
            InvalidateVisual();
        }
    }

    private void DrawRuler(
        DrawingContext context,
        Pen grid,
        IBrush text
    ) {
        context.DrawLine(grid, new Point(0, RULER_HEIGHT), new Point(Bounds.Width, RULER_HEIGHT));
        double availableWidth = Bounds.Width - 2 * INSET;
        int tickCount = Math.Max(1, (int)(availableWidth / 58d));
        long tickSpacing = Math.Max(1, (long)Math.Ceiling((double)m_lastFrame / tickCount));
        for (long frame = 0; frame <= m_lastFrame; frame += tickSpacing)
        {
            double x = Position((int)frame);
            var label = new FormattedText(
                frame.ToString(CultureInfo.CurrentCulture),
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                Typeface.Default,
                11,
                text
            );
            context.DrawText(label, new Point(x + 3, 5));
            context.DrawLine(grid, new Point(x, RULER_HEIGHT - 6), new Point(x, Bounds.Height));
        }
    }

    private void DrawKeys(
        DrawingContext context,
        IBrush keyBrush,
        IBrush accent
    ) {
        double centerY = KeyCenterY();
        foreach (EditorTimelineKey key in m_keys)
        {
            bool dragging = m_dragging && key.id == m_dragKey?.id;
            double x = Position(dragging ? m_dragFrame : key.frame);
            using IDisposable rotation = context.PushTransform(
                Matrix.CreateTranslation(-x, -centerY)
                * Matrix.CreateRotation(Math.PI / 4d)
                * Matrix.CreateTranslation(x, centerY)
            );
            context.FillRectangle(key.id == m_selectedKey ? accent : keyBrush, new Rect(x - 4, centerY - 4, 8, 8));
        }
    }

    private void DrawSpans(
        DrawingContext context,
        IBrush keyBrush
    ) {
        foreach (EditorTimelineKey key in m_keys)
        {
            if (key.spanEndFrameExclusive is not int endFrame || endFrame <= key.frame)
            {
                continue;
            }
            double start = Position(key.frame);
            double end = endFrame > m_lastFrame ? Bounds.Width - INSET + 5 : Position(endFrame);
            context.FillRectangle(keyBrush, new Rect(start, RULER_HEIGHT + 10, Math.Max(0, end - start - 1), 9));
        }
    }

    private EditorTimelineKey? PickKey(double x)
    {
        double distance = 7d;
        EditorTimelineKey? closest = null;
        foreach (EditorTimelineKey key in m_keys)
        {
            double gap = Math.Abs(Position(key.frame) - x);
            if (gap < distance)
            {
                closest = key;
                distance = gap;
            }
        }
        return closest;
    }

    private void UpdateGesture(double x)
    {
        if (m_dragKey is not { } key)
        {
            scrubbed?.Invoke(FrameAt(x));
            return;
        }
        if (m_dragging || Math.Abs(x - m_pressX) >= KEY_DRAG_THRESHOLD)
        {
            m_dragging = true;
            int destination = FrameAt(Position(key.frame) + x - m_pressX);
            if (destination != m_dragFrame)
            {
                m_dragFrame = destination;
                InvalidateVisual();
            }
        }
    }

    private void CancelGesture()
    {
        IPointer? pointer = m_pointer;
        m_pointer = null;
        m_dragKey = null;
        bool dragging = m_dragging;
        m_dragging = false;
        if (pointer?.Captured == this)
        {
            pointer.Capture(null);
        }
        if (dragging)
        {
            InvalidateVisual();
        }
    }

    private int FrameAt(double x)
    {
        double width = Math.Max(1, Bounds.Width - 2 * INSET);
        double fraction = Math.Clamp((x - INSET) / width, 0d, 1d);
        return (int)Math.Round(fraction * m_lastFrame, MidpointRounding.AwayFromZero);
    }

    private double KeyCenterY() => (Bounds.Height + RULER_HEIGHT) * 0.5;

    private double Position(int frame) => INSET + (Bounds.Width - 2 * INSET) * frame / Math.Max(1, m_lastFrame);

    private IBrush Brush(
        string key,
        IBrush fallback
    ) => this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;
}
