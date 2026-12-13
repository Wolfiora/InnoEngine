using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input;

namespace Inno.Adapter.Input;

/// <summary>
/// Accumulates backend-neutral platform events into complete runtime input snapshots.
/// </summary>
public sealed partial class EventInputBackend : IInputBackend
{
    private readonly Gamepad m_gamepad = new();

    private readonly HashSet<KeyCode> m_keysDown = [];
    private readonly HashSet<KeyCode> m_keysPressed = [];
    private readonly HashSet<KeyCode> m_keysReleased = [];
    private readonly HashSet<MouseButton> m_mouseButtonsDown = [];
    private readonly HashSet<MouseButton> m_mouseButtonsPressed = [];
    private readonly HashSet<MouseButton> m_mouseButtonsReleased = [];
    private readonly List<string> m_textInput = [];
    private readonly List<InputChange> m_changes = [];
    private readonly HashSet<KeyCode> m_compositionKeys = [];
    private readonly Lock m_sync = new();
    private readonly uint m_windowID;
    private readonly bool m_supportsTextInput;
    private TextComposition? m_composition;
    private Action<EventInputBackend>? m_disposeCallback;
    private IDisposable? m_subscription;
    private Vector2 m_mousePosition;
    private Vector2 m_mouseDelta;
    private Vector2 m_scrollDelta;
    private KeyModifier m_modifiers;
    private bool m_textHostConnected;
    private bool m_disposed;
    private bool m_focused = true;
    private bool m_suspended;

    /// <summary>
    /// Creates an event-backed input adapter for one platform window.
    /// </summary>
    /// <param name="windowID">
    /// The translated event window identifier, or zero to accept input from every window.
    /// </param>
    public EventInputBackend(uint windowID)
        : this(windowID, null, false) {}

    internal EventInputBackend(
        uint windowID,
        Action<EventInputBackend>? disposeCallback,
        bool supportsTextInput
    ) {
        m_windowID = windowID;
        m_supportsTextInput = supportsTextInput;
        m_textHostConnected = supportsTextInput;
        m_disposeCallback = disposeCallback;
    }

    /// <inheritdoc/>
    public void SetTextInput(TextInputRequest? request)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (request is not null && !m_supportsTextInput)
        {
            throw new NotSupportedException("The input source has no platform text-entry host.");
        }
        ObjectDisposedException.ThrowIf(request is not null && !m_textHostConnected, this);
        textInputRequest = request;
    }

    /// <summary>
    /// Applies one backend-neutral event translated by the owning platform application.
    /// </summary>
    /// <param name="evnt">
    /// The event observed before runtime dispatch.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="evnt"/> is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this backend is disposed.
    /// </exception>
    public void ProcessEvent(Event evnt)
    {
        ArgumentNullException.ThrowIfNull(evnt);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (evnt.isGlobalHandled || !Accepts(evnt))
        {
            return;
        }
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (evnt is ApplicationSuspensionChangedEvent suspension)
            {
                m_suspended = suspension.isSuspended;
            }
            if ((m_suspended || !m_focused)
                && evnt is KeyEvent
                   or MouseEvent
                   or TextInputEvent
                   or TextCompositionEvent
                   or GamepadEvent { kind: GamepadEventKind.ValueChanged }
            ) {
                return;
            }
            if (evnt is KeyEvent physicalKey) m_modifiers = physicalKey.modifiers;
            if (evnt is KeyPressedEvent composingKey && (composingKey.isTextInput || m_composition is not null))
            {
                m_compositionKeys.Add(composingKey.key);
                if (m_keysDown.Remove(composingKey.key))
                {
                    m_keysReleased.Add(composingKey.key);
                    m_changes.Add(new InputChange(InputChangeKind.KeyReleased, key: composingKey.key, modifiers: composingKey.modifiers));
                }
                return;
            }
            if (evnt is KeyReleasedEvent textKey && (m_compositionKeys.Remove(textKey.key) || textKey.isTextInput))
            {
                return;
            }
            if (evnt is WindowFocusChangedEvent focus) m_focused = focus.isFocused;
            if (evnt is WindowVisibilityChangedEvent { isVisible: false } or WindowCloseEvent) m_focused = false;
            if (evnt is GamepadEvent { kind: GamepadEventKind.ValueChanged } && !m_focused) return;
            if (evnt is GamepadEvent gamepad)
            {
                m_gamepadChanges.Add(gamepad);
                return;
            }
            switch (evnt)
            {
                case KeyPressedEvent key:
                    m_modifiers = key.modifiers;
                    m_changes.Add(new InputChange(InputChangeKind.KeyPressed, key: key.key, modifiers: key.modifiers, repeat: key.repeat));
                    if (!key.repeat && m_keysDown.Add(key.key))
                    {
                        m_keysPressed.Add(key.key);
                    }
                    break;
                case KeyReleasedEvent key:
                    m_modifiers = key.modifiers;
                    m_changes.Add(new InputChange(InputChangeKind.KeyReleased, key: key.key, modifiers: key.modifiers));
                    if (m_keysDown.Remove(key.key))
                    {
                        m_keysReleased.Add(key.key);
                    }
                    break;
                case TextCompositionEvent editing:
                    InputChangeKind kind = editing.composition is null
                                           ? InputChangeKind.CompositionCancelled
                                           : m_composition is null
                                             ? InputChangeKind.CompositionStarted
                                             : InputChangeKind.CompositionUpdated;
                    m_composition = editing.composition;
                    m_changes.Add(new InputChange(kind, composition: m_composition));
                    break;
                case TextInputEvent text:
                    m_textInput.Add(text.text);
                    m_composition = null;
                    m_changes.Add(new InputChange(InputChangeKind.TextCommitted, text: text.text));
                    break;
                case MouseButtonPressedEvent button:
                    m_changes.Add(
                        new InputChange(
                            InputChangeKind.ButtonPressed,
                            button: button.button,
                            position: m_mousePosition,
                            modifiers: m_modifiers
                        )
                    );
                    if (m_mouseButtonsDown.Add(button.button))
                    {
                        m_mouseButtonsPressed.Add(button.button);
                    }
                    break;
                case MouseButtonReleasedEvent button:
                    m_changes.Add(
                        new InputChange(
                            InputChangeKind.ButtonReleased,
                            button: button.button,
                            position: m_mousePosition,
                            modifiers: m_modifiers
                        )
                    );
                    if (m_mouseButtonsDown.Remove(button.button))
                    {
                        m_mouseButtonsReleased.Add(button.button);
                    }
                    break;
                case MouseMovedEvent movement:
                    var nextPosition = new Vector2(movement.x, movement.y);
                    m_mouseDelta += nextPosition - m_mousePosition;
                    m_mousePosition = nextPosition;
                    m_changes.Add(new InputChange(InputChangeKind.PointerMoved, position: nextPosition, modifiers: m_modifiers));
                    break;
                case MouseScrolledEvent scroll:
                    m_scrollDelta += new Vector2(scroll.offsetX, scroll.offsetY);
                    m_changes.Add(
                        new InputChange(
                            InputChangeKind.Scrolled,
                            position: new Vector2(scroll.offsetX, scroll.offsetY),
                            modifiers: m_modifiers
                        )
                    );
                    break;
                case WindowCloseEvent:
                case WindowFocusChangedEvent { isFocused: false }:
                case WindowVisibilityChangedEvent { isVisible: false }:
                case ApplicationSuspensionChangedEvent { isSuspended: true }:
                    if (m_composition is not null) m_changes.Add(new InputChange(InputChangeKind.CompositionCancelled));
                    m_composition = null;
                    m_compositionKeys.Clear();
                    m_changes.Add(new InputChange(InputChangeKind.FocusLost));
                    if (m_gamepads.Count != 0 || m_gamepadChanges.Count != 0) m_gamepadChanges.Add(null);
                    m_keysReleased.UnionWith(m_keysDown);
                    m_mouseButtonsReleased.UnionWith(m_mouseButtonsDown);
                    m_keysDown.Clear();
                    m_mouseButtonsDown.Clear();
                    m_keysPressed.Clear();
                    m_mouseButtonsPressed.Clear();
                    m_textInput.Clear();
                    m_mouseDelta = default(Vector2);
                    m_scrollDelta = default(Vector2);
                    m_modifiers = KeyModifier.None;
                    break;
            }
        }
    }

    /// <summary>
    /// Captures an immutable snapshot of the current observable state.
    /// </summary>
    /// <param name="frameIndex">
    /// The monotonic frame identity associated with this operation.
    /// </param>
    /// <returns>
    /// The validated input snapshot that represents the completed operation.
    /// </returns>
    public InputSnapshot Capture(long frameIndex)
    {
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            ApplyGamepadChanges();
            var snapshot = new InputSnapshot(
                frameIndex,
                m_keysDown,
                m_keysPressed,
                m_keysReleased,
                m_mouseButtonsDown,
                m_mouseButtonsPressed,
                m_mouseButtonsReleased,
                m_mousePosition,
                m_mouseDelta,
                m_scrollDelta,
                m_modifiers,
                m_textInput,
                m_changes,
                m_composition
            );
            m_keysPressed.Clear();
            m_keysReleased.Clear();
            m_mouseButtonsPressed.Clear();
            m_mouseButtonsReleased.Clear();
            m_mouseDelta = default(Vector2);
            m_scrollDelta = default(Vector2);
            m_textInput.Clear();
            m_changes.Clear();
            return snapshot;
        }
    }

    /// <summary>
    /// Releases the resources owned by this implementation.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        lock (m_sync)
        {
            RetireGamepads();
            m_disposed = true;
            textInputRequest = null;
            m_composition = null;
            m_compositionKeys.Clear();
            m_subscription?.Dispose();
            m_subscription = null;
            Action<EventInputBackend>? callback = m_disposeCallback;
            m_disposeCallback = null;
            callback?.Invoke(this);
            m_keysDown.Clear();
            m_keysPressed.Clear();
            m_keysReleased.Clear();
            m_mouseButtonsDown.Clear();
            m_mouseButtonsPressed.Clear();
            m_mouseButtonsReleased.Clear();
            m_textInput.Clear();
            m_changes.Clear();
        }
    }

    internal TextInputRequest? textInputRequest { get; private set; }

    internal void ConnectSource(IDisposable subscription) => m_subscription = subscription;

    internal void DisconnectSource()
    {
        m_textHostConnected = false;
        textInputRequest = null;
        m_subscription?.Dispose();
        m_subscription = null;
        m_disposeCallback = null;
    }

    private bool Accepts(Event evnt)
        => m_windowID == 0 || evnt switch
        {
            KeyEvent key => key.windowID == m_windowID,
            TextInputEvent text => text.windowID == m_windowID,
            TextCompositionEvent text => text.windowID == m_windowID,
            MouseEvent mouse => mouse.windowID == m_windowID,
            WindowEvent window => window.windowID == m_windowID,
            ApplicationSuspensionChangedEvent => true,
            GamepadEvent => true,
            _ => false
        };
}
