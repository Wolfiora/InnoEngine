using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Input;

namespace Inno.Adapter.Input;

/// <summary>
/// Routes backend-neutral platform events through Core Events to isolated runtime-session input backends.
/// </summary>
public sealed class EventInputSource : IInputEventSource
{
    private readonly List<EventInputBackend> m_backends = [];
    private readonly Dictionary<Guid, Dictionary<GamepadControl, double>> m_gamepads = [];
    private readonly EventDispatcher m_events = new();
    private readonly EventHub m_inputHub;
    private readonly uint m_windowID;
    private readonly bool m_supportsTextInput;
    private bool m_disposed;
    private bool m_gamepadFocused = true;
    private bool m_suspended;

    /// <summary>
    /// Creates an input source restricted to one window, or to all windows when the identifier is zero.
    /// </summary>
    /// <param name="windowID">
    /// The platform window identifier accepted by this source; zero accepts events from every window.
    /// </param>
    /// <param name="supportsTextInput">
    /// Whether the product owns a platform text-entry path for requests from this source.
    /// </param>
    public EventInputSource(
        uint windowID,
        bool supportsTextInput = false
    ) {
        m_windowID = windowID;
        m_supportsTextInput = supportsTextInput;
        m_inputHub = m_events.CreateHub();
    }

    /// <inheritdoc/>
    public IReadOnlyList<Guid> connectedGamepads
    {
        get
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            return Array.AsReadOnly(m_gamepads.Keys.ToArray());
        }
    }

    /// <inheritdoc/>
    public TextInputRequest? textInputRequest
    {
        get
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            TextInputRequest? requested = null;
            foreach (EventInputBackend backend in m_backends)
            {
                if (backend.textInputRequest is not { } area) continue;
                if (requested is not null)
                {
                    throw new InvalidOperationException("Multiple sessions requested text entry from the same input source.");
                }
                requested = area;
            }
            return requested;
        }
    }

    /// <summary>
    /// Creates one isolated backend that receives subsequent events from this source.
    /// </summary>
    /// <returns>
    /// A caller-owned backend whose disposal unregisters it from this source.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this source has been disposed.
    /// </exception>
    public IInputBackend CreateBackend()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        var backend = new EventInputBackend(m_windowID, RemoveBackend, m_supportsTextInput);
        backend.ConnectSource(m_inputHub.Listen<Event>(backend.ProcessEvent));
        backend.ProcessEvent(new WindowFocusChangedEvent(m_windowID, m_gamepadFocused));
        if (m_suspended) backend.ProcessEvent(new ApplicationSuspensionChangedEvent(true));
        foreach ((Guid connection, Dictionary<GamepadControl, double> controls) in m_gamepads)
        {
            backend.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.Connected));
            foreach ((GamepadControl control, double value) in controls)
            {
                backend.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.ValueChanged, control, value));
            }
        }
        m_backends.Add(backend);
        return backend;
    }

    /// <summary>
    /// Dispatches one translated platform event to active session backends, honoring event consumption.
    /// </summary>
    /// <param name="evnt">
    /// The backend-neutral event produced by a platform adapter.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="evnt"/> is null.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this source has been disposed.
    /// </exception>
    public void ProcessEvent(Event evnt)
    {
        ArgumentNullException.ThrowIfNull(evnt);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (evnt is WindowFocusChangedEvent focus && (m_windowID == 0 || focus.windowID == m_windowID))
        {
            m_gamepadFocused = focus.isFocused;
        }
        if (evnt is ApplicationSuspensionChangedEvent suspension) m_suspended = suspension.isSuspended;
        if (evnt is GamepadEvent { kind: GamepadEventKind.ValueChanged } && (!m_gamepadFocused || m_suspended)) return;
        if (!evnt.isGlobalHandled && evnt is GamepadEvent gamepad)
        {
            if (gamepad.kind == GamepadEventKind.Connected)
            {
                m_gamepads.TryAdd(gamepad.connection, []);
            }
            else if (gamepad.kind == GamepadEventKind.Disconnected)
            {
                m_gamepads.Remove(gamepad.connection);
            }
            else if (m_gamepads.TryGetValue(gamepad.connection, out Dictionary<GamepadControl, double>? controls))
            {
                controls[gamepad.control] = gamepad.value;
            }
        }
        bool windowReset = evnt is WindowEvent window && (m_windowID == 0 || window.windowID == m_windowID)
                           && evnt is WindowFocusChangedEvent { isFocused: false }
                              or WindowVisibilityChangedEvent { isVisible: false }
                              or WindowCloseEvent;
        if (windowReset) m_gamepadFocused = false;
        if (windowReset || evnt is ApplicationSuspensionChangedEvent { isSuspended: true })
        {
            foreach (Dictionary<GamepadControl, double> controls in m_gamepads.Values)
            {
                controls.Clear();
            }
        }
        m_events.Emit(evnt);
    }

    /// <summary>
    /// Disconnects all session backends and rejects subsequent event delivery.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_inputHub.Dispose();
        EventInputBackend[] snapshot = m_backends.ToArray();
        m_backends.Clear();
        foreach (EventInputBackend backend in snapshot)
        {
            foreach (Guid connection in m_gamepads.Keys)
            {
                backend.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.Disconnected));
            }
            backend.DisconnectSource();
        }
        m_gamepads.Clear();
    }

    private void RemoveBackend(EventInputBackend backend) => m_backends.Remove(backend);
}
