using System;
using System.Collections.Generic;
using Inno.Core.Input;

namespace Inno.Input.Runtime;

internal sealed partial class InputActionEvaluator
{
    private bool ApplyChange(
        InputChange change,
        bool consumed
    ) {
        switch (change.kind)
        {
            case InputChangeKind.KeyPressed:
                return !consumed && !change.repeat && m_keys.Add(change.key);
            case InputChangeKind.KeyReleased:
                return m_keys.Remove(change.key);
            case InputChangeKind.ButtonPressed:
                return !consumed && m_buttons.Add(change.button);
            case InputChangeKind.ButtonReleased:
                return m_buttons.Remove(change.button);
            case InputChangeKind.FocusLost:
                Reset();
                return true;
            default:
                return false;
        }
    }

    private bool ApplyDeviceChange(
        InputDeviceChange change,
        bool consumed
    ) {
        switch (change.kind)
        {
            case InputDeviceChangeKind.Connected:
                m_devices.TryAdd(change.instance, new Device(change.typeID));
                return false;
            case InputDeviceChangeKind.Disconnected:
                return m_devices.Remove(change.instance);
            case InputDeviceChangeKind.ValueChanged when change.controlID is { } controlID
                                                         && m_devices.TryGetValue(change.instance, out Device? device):
                float value = consumed ? 0 : (float)Math.Clamp(change.value, -1, 1);
                if (device.controls.GetValueOrDefault(controlID) == value) return false;
                if (value == 0)
                {
                    device.controls.Remove(controlID);
                }
                else
                {
                    device.controls[controlID] = value;
                }
                return true;
            default:
                return false;
        }
    }

    private float ReadControl(Binding binding)
    {
        if (!binding.recognized) return 0;
        if (binding.key is { } key) return m_keys.Contains(key) ? 1 : 0;
        if (binding.button is { } button) return m_buttons.Contains(button) ? 1 : 0;

        (string deviceID, string controlID) = binding.control;
        float best = 0;
        foreach (Device device in m_devices.Values)
        {
            if (device.id != deviceID || !device.controls.TryGetValue(controlID, out float value)) continue;
            if (Math.Abs(value) > Math.Abs(best)) best = value;
        }
        return best;
    }

    private KeyModifier ReadModifiers()
    {
        KeyModifier modifiers = KeyModifier.None;
        if (m_keys.Contains(KeyCode.LeftAlt) || m_keys.Contains(KeyCode.RightAlt)) modifiers |= KeyModifier.Alt;
        if (m_keys.Contains(KeyCode.LeftCtrl) || m_keys.Contains(KeyCode.RightCtrl)) modifiers |= KeyModifier.Control;
        if (m_keys.Contains(KeyCode.LeftShift) || m_keys.Contains(KeyCode.RightShift)) modifiers |= KeyModifier.Shift;
        if (m_keys.Contains(KeyCode.LeftSuper) || m_keys.Contains(KeyCode.RightSuper)) modifiers |= KeyModifier.Super;
        return modifiers;
    }

    private sealed class Device(string typeID)
    {
        internal readonly Dictionary<string, float> controls = new(StringComparer.Ordinal);
        internal readonly string id = typeID;
    }
}
