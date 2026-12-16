using System;
using Inno.Core.Input;
using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Reassigns a stable input binding slot in one open native asset draft.
/// </summary>
public sealed class InputBindingEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent profile asset identity.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the exact revision on which the capture or explicit assignment was based.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets the stable action ID.
    /// </summary>
    [SerializableProperty]
    public string actionID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the stable binding slot ID.
    /// </summary>
    [SerializableProperty]
    public string bindingID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the assigned device protocol ID, or an empty string to clear the slot.
    /// </summary>
    [SerializableProperty]
    public string deviceID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the assigned control ID, or an empty string to clear the slot.
    /// </summary>
    [SerializableProperty]
    public string controlID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the modifiers required by the new control.
    /// </summary>
    [SerializableProperty]
    public KeyModifier modifiers { get; set; }
}
