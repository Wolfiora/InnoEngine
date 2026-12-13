using System;
using System.Collections.Generic;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Input;

namespace Inno.Adapter.Input;

public sealed partial class EventInputBackend
{
    private readonly Dictionary<Guid, InputDeviceConnection> m_gamepads = [];
    private readonly List<GamepadEvent?> m_gamepadChanges = [];
    private IInputDeviceSource? m_devices;

    /// <inheritdoc/>
    public void AttachDevices(IInputDeviceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_devices is not null)
            {
                throw new InvalidOperationException("The backend already belongs to an input session.");
            }
            m_devices = source;
        }
    }

    private void ApplyGamepadChanges()
    {
        if (m_gamepadChanges.Count == 0) return;
        IInputDeviceSource source = m_devices ?? throw new InvalidOperationException("Gamepad capture requires an attached input session.");
        GamepadEvent?[] pending = m_gamepadChanges.ToArray();
        m_gamepadChanges.Clear();
        foreach (GamepadEvent? change in pending)
        {
            if (change is null)
            {
                foreach (InputDeviceConnection connected in m_gamepads.Values)
                {
                    foreach (GamepadControl control in Enum.GetValues<GamepadControl>())
                    {
                        connected.SetValue(m_gamepad.GetControlID(control), 0);
                    }
                }
                continue;
            }
            switch (change.kind)
            {
                case GamepadEventKind.Connected:
                    if (!m_gamepads.ContainsKey(change.connection))
                    {
                        m_gamepads.Add(change.connection, source.ConnectDevice(Gamepad.TYPE_ID));
                    }
                    break;
                case GamepadEventKind.ValueChanged:
                    if (m_gamepads.TryGetValue(change.connection, out InputDeviceConnection? device))
                    {
                        device.SetValue(m_gamepad.GetControlID(change.control), change.value);
                    }
                    break;
                case GamepadEventKind.Disconnected:
                    if (m_gamepads.Remove(change.connection, out InputDeviceConnection? removed)) removed.Dispose();
                    break;
            }
        }
    }

    private void RetireGamepads()
    {
        foreach (InputDeviceConnection device in m_gamepads.Values)
        {
            device.Dispose();
        }
        m_gamepads.Clear();
        m_gamepadChanges.Clear();
        m_devices = null;
    }
}
