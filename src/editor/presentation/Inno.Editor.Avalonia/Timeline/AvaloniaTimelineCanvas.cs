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
    IReadOnlyList<IReadOnlyList<EditorTimelineKey>> rows,
    int activeRow,
    bool compact
) : Control
{
    private const double INSET = 16;
    internal const double RULER_HEIGHT = 25;
    internal const double ROW_HEIGHT = 26;
    private const double KEY_DRAG_THRESHOLD = 4;

    private readonly EditorTimelineKey[][] m_rows = rows
        .Select(keys => keys.Where(key => key.frame >= 0 && key.frame < frameCount)
            .OrderBy(static key => key.frame)
            .ToArray())
        .ToArray();

    private readonly int m_lastFrame = frameCount - 1;
    private readonly Inno.Core.Execution.CollectibleObservers<Action<int>> m_scrubbedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Guid>> m_selectedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Guid, int>> m_moveRequestedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<int, Guid, int>> m_rowMoveRequestedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_deleteRequestedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_addRequestedObservers = new();
    private IPointer? m_pointer;
    private bool m_showSpans;
    private int m_frame;
    private Guid m_selectedKey;
    private EditorTimelineKey? m_dragKey;
    private int m_pressedRow = -1;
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
        var gridPen = new Pen(grid);
        if (compact)
        {
            IBrush selectedRow = Brush("EditorSceneRowBrush", surface);
            for (int row = 0; row < m_rows.Length; row++)
            {
                double y = RULER_HEIGHT + row * ROW_HEIGHT;
                if (row == activeRow)
                {
                    context.FillRectangle(selectedRow, new Rect(0, y, Bounds.Width, ROW_HEIGHT));
                }
                context.DrawLine(gridPen, new Point(0, y + ROW_HEIGHT), new Point(Bounds.Width, y + ROW_HEIGHT));
            }
        }
        DrawRuler(context, gridPen, text);
        for (int row = 0; row < m_rows.Length; row++)
        {
            if (ShowSpans(row))
            {
                DrawSpans(context, keyBrush, row);
            }
            else
            {
                DrawKeys(context, keyBrush, accent, row);
            }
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

    internal event Action<int>? scrubbed
    {
        add => m_scrubbedObservers.Add(value);
        remove => m_scrubbedObservers.Remove(value);
    }

    internal event Action<Guid>? selected
    {
        add => m_selectedObservers.Add(value);
        remove => m_selectedObservers.Remove(value);
    }

    internal event Action<Guid, int>? moveRequested
    {
        add => m_moveRequestedObservers.Add(value);
        remove => m_moveRequestedObservers.Remove(value);
    }

    internal event Action<int, EditorTimelineKey?>? rowSelected;

    internal event Action<int, Guid, int>? rowMoveRequested
    {
        add => m_rowMoveRequestedObservers.Add(value);
        remove => m_rowMoveRequestedObservers.Remove(value);
    }

    internal event Action? deleteRequested
    {
        add => m_deleteRequestedObservers.Add(value);
        remove => m_deleteRequestedObservers.Remove(value);
    }

    internal event Action? addRequested
    {
        add => m_addRequestedObservers.Add(value);
        remove => m_addRequestedObservers.Remove(value);
    }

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
        m_pressedRow = point.Y < RULER_HEIGHT ? -1 : compact ? (int)((point.Y - RULER_HEIGHT) / ROW_HEIGHT) : 0;
        if (m_pressedRow >= 0 && m_pressedRow < m_rows.Length && !ShowSpans(m_pressedRow)
            && Math.Abs(point.Y - KeyCenterY(m_pressedRow)) <= 10
        ) {
            m_dragKey = PickKey(m_pressedRow, point.X);
        }

        if (m_dragKey is { } chosen)
        {
            m_dragFrame = chosen.frame;
            if (m_pressedRow == activeRow)
            {
                m_selectedObservers.snapshot?.Invoke(chosen.id);
            }
        }
        else
        {
            m_scrubbedObservers.snapshot?.Invoke(FrameAt(point.X));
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
            int row = m_pressedRow;
            CancelGesture();
            if (row >= 0 && row < m_rows.Length && row != activeRow)
            {
                rowSelected?.Invoke(row, key);
            }
            if (commit && key is { } dragged && destination != dragged.frame)
            {
                m_moveRequestedObservers.snapshot?.Invoke(dragged.id, destination);
                m_rowMoveRequestedObservers.snapshot?.Invoke(row, dragged.id, destination);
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
            m_deleteRequestedObservers.snapshot?.Invoke();
        }
        else if (m_pointer is null && args.Key == Key.K)
        {
            m_addRequestedObservers.snapshot?.Invoke();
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
        IBrush accent,
        int row
    ) {
        double centerY = KeyCenterY(row);
        foreach (EditorTimelineKey key in m_rows[row])
        {
            bool dragging = m_dragging && row == m_pressedRow && key.id == m_dragKey?.id;
            double x = Position(dragging ? m_dragFrame : key.frame);
            using IDisposable rotation = context.PushTransform(
                Matrix.CreateTranslation(-x, -centerY)
                * Matrix.CreateRotation(Math.PI / 4d)
                * Matrix.CreateTranslation(x, centerY)
            );
            IBrush fill = dragging || (row == activeRow && key.id == m_selectedKey) ? accent : keyBrush;
            context.FillRectangle(fill, new Rect(x - 3.5, centerY - 3.5, 7, 7));
        }
    }

    private void DrawSpans(
        DrawingContext context,
        IBrush keyBrush,
        int row
    ) {
        foreach (EditorTimelineKey key in m_rows[row])
        {
            if (key.spanEndFrameExclusive is not int endFrame || endFrame <= key.frame)
            {
                continue;
            }
            double start = Position(key.frame);
            double end = endFrame > m_lastFrame ? Bounds.Width - INSET + 5 : Position(endFrame);
            context.FillRectangle(keyBrush, new Rect(start, KeyCenterY(row) - 4.5, Math.Max(0, end - start - 1), 9));
        }
    }

    private EditorTimelineKey? PickKey(
        int row,
        double x
    ) {
        double distance = 7d;
        EditorTimelineKey? closest = null;
        foreach (EditorTimelineKey key in m_rows[row])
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
            m_scrubbedObservers.snapshot?.Invoke(FrameAt(x));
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
        m_pressedRow = -1;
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

    private double KeyCenterY(int row)
        => compact
           ? RULER_HEIGHT + (row + 0.5) * ROW_HEIGHT
           : (Bounds.Height + RULER_HEIGHT) * 0.5;

    private bool ShowSpans(int row) => m_showSpans && row == activeRow;

    private double Position(int frame) => INSET + (Bounds.Width - 2 * INSET) * frame / Math.Max(1, m_lastFrame);

    private IBrush Brush(
        string key,
        IBrush fallback
    ) => this.TryFindResource(key, ActualThemeVariant, out object? value) && value is IBrush brush ? brush : fallback;
}
