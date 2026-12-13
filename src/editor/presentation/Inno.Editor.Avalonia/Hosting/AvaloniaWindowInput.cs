using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Inno.Core.Events;
using Inno.Core.Input;

using EngineMouseButton = Inno.Core.Input.MouseButton;
using EngineTextInputEvent = Inno.Core.Events.TextInputEvent;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaWindowInput
{
    internal static readonly AttachedProperty<bool> CAPTURES_KEYBOARD = AvaloniaProperty
        .RegisterAttached<AvaloniaWindowInput, InputElement, bool>("CapturesKeyboard");

    private static readonly IReadOnlyDictionary<PhysicalKey, KeyCode> KEYS = MapPhysicalKeys();
    private readonly Window m_window;
    private readonly uint m_windowID;
    private readonly Action<Event> m_enqueue;
    private readonly Dictionary<PhysicalKey, bool> m_pressed = [];

    internal AvaloniaWindowInput(
        Window window,
        uint windowID,
        Action<Event> enqueue
    ) {
        m_window = window;
        m_windowID = windowID;
        m_enqueue = enqueue;
        window.Deactivated += OnDeactivated;
        window.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.PointerWheelChangedEvent, OnWheelChanged, RoutingStrategies.Bubble, handledEventsToo: true);
        window.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    internal static EngineMouseButton? GetButton(PointerUpdateKind update)
        => update switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => EngineMouseButton.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => EngineMouseButton.Right,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => EngineMouseButton.Middle,
        PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => EngineMouseButton.XButton1,
        PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => EngineMouseButton.XButton2,
        _ => null
    };

    internal static KeyModifier GetModifiers(KeyModifiers modifiers)
    {
        KeyModifier result = KeyModifier.None;
        if ((modifiers & KeyModifiers.Alt) != 0) result |= KeyModifier.Alt;
        if ((modifiers & KeyModifiers.Control) != 0) result |= KeyModifier.Control;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= KeyModifier.Shift;
        if ((modifiers & KeyModifiers.Meta) != 0) result |= KeyModifier.Super;
        return result;
    }

    internal static KeyCode GetPhysicalKey(PhysicalKey key) => KEYS.GetValueOrDefault(key);

    private void OnDeactivated(
        object? sender,
        EventArgs args
    ) => m_pressed.Clear();

    private void OnKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        if (!args.Handled && args.Source is not TextBox && KEYS.TryGetValue(args.PhysicalKey, out KeyCode key))
        {
            // The IME can commit before key down and expose the ordinary key again on release.
            bool repeat = m_pressed.TryGetValue(args.PhysicalKey, out bool isTextInput);
            isTextInput |= args.Key == Key.ImeProcessed;
            m_pressed[args.PhysicalKey] = isTextInput;
            m_enqueue(new KeyPressedEvent(m_windowID, key, GetModifiers(args.KeyModifiers), repeat, isTextInput));
        }
    }

    private void OnKeyUp(
        object? sender,
        KeyEventArgs args
    ) {
        if (m_pressed.Remove(args.PhysicalKey, out bool isTextInput) && KEYS.TryGetValue(args.PhysicalKey, out KeyCode key))
        {
            m_enqueue(new KeyReleasedEvent(m_windowID, key, GetModifiers(args.KeyModifiers), isTextInput));
        }
    }

    private void OnPointerMoved(
        object? sender,
        PointerEventArgs args
    ) => ReportPosition(args);

    private void OnPointerPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        if (GetButton(args.GetCurrentPoint(m_window).Properties.PointerUpdateKind) is { } button)
        {
            ReportPosition(args);
            m_enqueue(new MouseButtonPressedEvent(m_windowID, button));
        }
    }

    private void OnPointerReleased(
        object? sender,
        PointerReleasedEventArgs args
    ) {
        if (GetButton(args.GetCurrentPoint(m_window).Properties.PointerUpdateKind) is { } button)
        {
            ReportPosition(args);
            m_enqueue(new MouseButtonReleasedEvent(m_windowID, button));
        }
    }

    private void OnWheelChanged(
        object? sender,
        PointerWheelEventArgs args
    ) {
        ReportPosition(args);
        m_enqueue(new MouseScrolledEvent(m_windowID, (float)args.Delta.X, (float)args.Delta.Y));
    }

    private void OnTextInput(
        object? sender,
        TextInputEventArgs args
    ) {
        if (!args.Handled && !string.IsNullOrEmpty(args.Text))
        {
            m_enqueue(new EngineTextInputEvent(m_windowID, args.Text));
        }
    }

    private void ReportPosition(PointerEventArgs args)
    {
        Point point = args.GetPosition(m_window);
        m_enqueue(new MouseMovedEvent(m_windowID, (float)point.X, (float)point.Y));
    }

    private static Dictionary<PhysicalKey, KeyCode> MapPhysicalKeys()
    {
        var keys = new Dictionary<PhysicalKey, KeyCode>
        {
            [PhysicalKey.Backquote] = KeyCode.Tilde,
            [PhysicalKey.BracketLeft] = KeyCode.LeftBracket,
            [PhysicalKey.BracketRight] = KeyCode.RightBracket,
            [PhysicalKey.Equal] = KeyCode.Plus,
            [PhysicalKey.AltLeft] = KeyCode.LeftAlt,
            [PhysicalKey.AltRight] = KeyCode.RightAlt,
            [PhysicalKey.ControlLeft] = KeyCode.LeftCtrl,
            [PhysicalKey.ControlRight] = KeyCode.RightCtrl,
            [PhysicalKey.MetaLeft] = KeyCode.LeftSuper,
            [PhysicalKey.MetaRight] = KeyCode.RightSuper,
            [PhysicalKey.ShiftLeft] = KeyCode.LeftShift,
            [PhysicalKey.ShiftRight] = KeyCode.RightShift,
            [PhysicalKey.ArrowDown] = KeyCode.DownArrow,
            [PhysicalKey.ArrowLeft] = KeyCode.LeftArrow,
            [PhysicalKey.ArrowRight] = KeyCode.RightArrow,
            [PhysicalKey.ArrowUp] = KeyCode.UpArrow,
            [PhysicalKey.NumPadEnter] = KeyCode.Enter
        };
        for (int digit = 0; digit <= 9; digit++)
        {
            keys.Add(PhysicalKey.Digit0 + digit, KeyCode.D0 + digit);
        }
        foreach (KeyCode key in Enum.GetValues<KeyCode>())
        {
            if (Enum.TryParse(key.ToString(), out PhysicalKey physical))
            {
                keys.TryAdd(physical, key);
            }
        }
        return keys;
    }
}
