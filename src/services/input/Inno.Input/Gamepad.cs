using System;
using Inno.Core.Input;

namespace Inno.Input;

/// <summary>
/// Queries standard gamepads through the same session-owned device protocol as plugin devices.
/// </summary>
public static class Gamepad
{
    /// <summary>
    /// The stable standard gamepad protocol identity.
    /// </summary>
    public const string C_TYPE_ID = "inno.input.gamepad";

    /// <summary>
    /// Gets a control's stable identifier in device snapshots and ordered changes.
    /// </summary>
    /// <param name="control">
    /// The physical control.
    /// </param>
    /// <returns>
    /// The case-sensitive protocol control name.
    /// </returns>
    public static string GetControlID(GamepadControl control)
    {
        if (!Enum.IsDefined(control)) throw new ArgumentOutOfRangeException(nameof(control));
        return control.ToString();
    }

    /// <summary>
    /// Reads a control, applying an explicit rescaled dead zone to axes and triggers.
    /// Raw snapshot values remain unchanged. Buttons do not repeat automatically; repeated navigation belongs to its consumer.
    /// </summary>
    /// <param name="device">
    /// A connected standard gamepad snapshot.
    /// </param>
    /// <param name="control">
    /// The control to read.
    /// </param>
    /// <param name="deadZone">
    /// Axis magnitude below which the result is zero; from zero inclusive to one exclusive.
    /// </param>
    /// <returns>
    /// The normalized value after dead-zone rescaling, or zero for an unreported control.
    /// </returns>
    public static double GetValue(
        InputDeviceState device,
        GamepadControl control,
        double deadZone = 0.15
    ) {
        ArgumentNullException.ThrowIfNull(device);
        if (device.typeID != C_TYPE_ID)
        {
            throw new ArgumentException("The device does not implement the standard gamepad protocol.", nameof(device));
        }
        if (!double.IsFinite(deadZone) || deadZone < 0 || deadZone >= 1)
        {
            throw new ArgumentOutOfRangeException(nameof(deadZone));
        }
        double value = device.controls.TryGetValue(GetControlID(control), out double raw) ? raw : 0;
        return control >= GamepadControl.South ? value : Math.Sign(value) * Math.Max(0, (Math.Abs(value) - deadZone) / (1 - deadZone));
    }
}
