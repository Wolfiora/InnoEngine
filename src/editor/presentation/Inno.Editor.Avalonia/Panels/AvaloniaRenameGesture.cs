using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaRenameGesture
{
    internal const Key KEY = Key.F2;
    private readonly TimeSpan m_renameWindow = TimeSpan.FromSeconds(1.5);

    internal InlineEditableCaption ReplaceLabel(
        Panel parent,
        TextBlock label
    ) {
        int index = parent.Children.IndexOf(label);
        int column = Grid.GetColumn(label);
        parent.Children.RemoveAt(index);
        var caption = new InlineEditableCaption(label, this);
        Grid.SetColumn(caption, column);
        parent.Children.Insert(index, caption);
        return caption;
    }

    internal bool IsEditingSource(object? source)
        => (source as Visual)?.FindAncestorOfType<TextBox>(includeSelf: true) is not null;

    internal bool Matches(KeyEventArgs args) => args.Key == KEY && args.KeyModifiers == KeyModifiers.None;

    internal void Bind(
        Control caption,
        Action rename
    ) {
        long previous = 0;
        Point? press = null;
        Point lastClick = default;
        caption.AddHandler(InputElement.PointerPressedEvent, (
            _,
            args
        ) =>
        {
            bool singleClick = args.Pointer.Type == PointerType.Mouse && args.ClickCount == 1;
            bool unmodifiedLeft = args.KeyModifiers == KeyModifiers.None && args.GetCurrentPoint(caption).Properties.IsLeftButtonPressed;
            press = singleClick && unmodifiedLeft ? args.GetPosition(caption) : null;
            if (press is null)
            {
                previous = 0;
            }
        }, handledEventsToo: true);
        caption.AddHandler(InputElement.PointerReleasedEvent, (
            _,
            args
        ) =>
        {
            Point? start = press;
            press = null;
            Point end = args.GetPosition(caption);
            if (start is not { } point || args.InitialPressMouseButton != MouseButton.Left
                || !new Rect(caption.Bounds.Size).Contains(end) || !Near(point, end)
            ) {
                previous = 0;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            TimeSpan elapsed = Stopwatch.GetElapsedTime(previous, now);
            TimeSpan doubleTap = caption.GetPlatformSettings()?.GetDoubleTapTime(args.Pointer.Type)
                                 ?? TimeSpan.FromMilliseconds(500);
            if (previous != 0 && elapsed > doubleTap && elapsed <= doubleTap + m_renameWindow && Near(lastClick, end))
            {
                previous = 0;
                rename();
                return;
            }
            previous = now;
            lastClick = end;
        }, handledEventsToo: true);
        caption.PointerExited += (
            _,
            _
        ) =>
        {
            press = null;
            previous = 0;
        };
    }

    private bool Near(
        Point left,
        Point right
    ) => Math.Abs(left.X - right.X) <= 4 && Math.Abs(left.Y - right.Y) <= 4;
}
