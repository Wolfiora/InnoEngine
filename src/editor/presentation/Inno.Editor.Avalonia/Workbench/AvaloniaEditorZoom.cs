using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaEditorZoom
{
    internal const int DEFAULT_PERCENT = 100;
    private const int MIN_PERCENT = 60;
    private const int MAX_PERCENT = 200;
    private const int STEP_PERCENT = 10;

    private readonly ScaleTransform m_transform = new(1, 1);

    internal int percent { get; private set; } = DEFAULT_PERCENT;

    internal void SetPercent(int value)
    {
        percent = Math.Clamp(value, MIN_PERCENT, MAX_PERCENT);
        m_transform.ScaleX = percent / 100.0;
        m_transform.ScaleY = m_transform.ScaleX;
    }

    internal void ZoomIn() => SetPercent(percent + STEP_PERCENT);

    internal void ZoomOut() => SetPercent(percent - STEP_PERCENT);

    internal void Reset() => SetPercent(DEFAULT_PERCENT);

    internal LayoutTransformControl Wrap(Control content) => new() { Child = content, LayoutTransform = m_transform };

    internal void Attach(Window window)
    {
        window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        window.Closed += OnClosed;
    }

    internal void Detach(Window window)
    {
        window.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        window.Closed -= OnClosed;
    }

    private void OnClosed(
        object? sender,
        EventArgs args
    ) {
        if (sender is Window window)
        {
            Detach(window);
        }
    }

    private void OnKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        Window? window = sender as Window;
        if (window?.FocusManager?.GetFocusedElement() is InputElement focused
            && focused.GetValue(AvaloniaWindowInput.CAPTURES_KEYBOARD)
        ) {
            return;
        }
        KeyModifiers primary = window?.GetPlatformSettings()?.HotkeyConfiguration.CommandModifiers ?? KeyModifiers.Control;
        if (args.KeyModifiers == primary || args.KeyModifiers == (primary | KeyModifiers.Shift))
        {
            switch (args.Key)
            {
                case Key.OemPlus:
                case Key.Add:
                    ZoomIn();
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    ZoomOut();
                    break;
                case Key.D0:
                case Key.NumPad0:
                    Reset();
                    break;
                default:
                    return;
            }
            args.Handled = true;
        }
    }
}
