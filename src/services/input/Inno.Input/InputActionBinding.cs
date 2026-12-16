using System;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;

namespace Inno.Input;

/// <summary>
/// Describes a stable binding slot and its contribution to an action.
/// </summary>
public struct InputActionBinding : ISerializable
{
    /// <summary>
    /// The stable protocol ID for physical keyboard keys.
    /// </summary>
    public const string KEYBOARD_ID = "inno.input.keyboard";

    /// <summary>
    /// The stable protocol ID for physical pointer buttons.
    /// </summary>
    public const string POINTER_ID = "inno.input.pointer";

    /// <summary>
    /// Creates an unassigned binding slot with an X contribution of one.
    /// </summary>
    public InputActionBinding() {}

    /// <summary>
    /// Gets or sets the stable slot ID within the action. Changing the assigned control preserves the slot ID.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the device protocol ID, or an empty value for an unassigned slot.
    /// </summary>
    [SerializableProperty]
    public string deviceID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the case-sensitive control ID, using the key or button enum name for built-in digital controls.
    /// </summary>
    [SerializableProperty]
    public string controlID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the admitted physical keyboard modifiers required simultaneously.
    /// </summary>
    [SerializableProperty]
    public KeyModifier modifiers { get; set; }

    /// <summary>
    /// Gets or sets the scalar dead zone, from zero inclusive to one exclusive. Values above it are rescaled.
    /// </summary>
    [SerializableProperty]
    public float deadZone { get; set; }

    /// <summary>
    /// Gets or sets the signed contribution per axis. Only X is used for buttons and scalar axes.
    /// </summary>
    [SerializableProperty]
    public Vector2 direction { get; set; } = new(1, 0);

    /// <summary>
    /// Gets or sets an optional, case-sensitive session processor ID. Missing processors leave this slot inactive.
    /// </summary>
    [SerializableProperty]
    public string processorID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets neutral configuration text interpreted by the selected processor.
    /// </summary>
    [SerializableProperty]
    public string processorConfig { get; set; } = string.Empty;

    internal bool IsValid()
        => !string.IsNullOrWhiteSpace(id)
           && (deviceID == string.Empty && controlID == string.Empty
               || !string.IsNullOrWhiteSpace(deviceID) && !string.IsNullOrWhiteSpace(controlID))
           && (modifiers & ~(KeyModifier.Alt | KeyModifier.Control | KeyModifier.Shift | KeyModifier.Super)) == 0
           && float.IsFinite(deadZone) && deadZone >= 0 && deadZone < 1
           && float.IsFinite(direction.x) && Math.Abs(direction.x) <= 1
           && float.IsFinite(direction.y) && Math.Abs(direction.y) <= 1
           && processorID is not null && processorConfig is not null;
}
