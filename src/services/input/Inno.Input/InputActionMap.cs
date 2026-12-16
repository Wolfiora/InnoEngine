using Inno.Core.Serialization;

namespace Inno.Input;

/// <summary>
/// Groups actions that activate together and share an input priority.
/// </summary>
public struct InputActionMap : ISerializable
{
    /// <summary>
    /// Creates an empty enabled map. Assign a stable ID before saving the profile.
    /// </summary>
    public InputActionMap() {}

    /// <summary>
    /// Gets or sets the stable, case-sensitive map ID, unique within the profile.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets priority over other active maps. Equal priorities use ordinal map ID order.
    /// </summary>
    [SerializableProperty]
    public int priority { get; set; }

    /// <summary>
    /// Gets or sets whether the map starts enabled in a new session.
    /// </summary>
    [SerializableProperty]
    public bool enabledByDefault { get; set; } = true;

    /// <summary>
    /// Gets or sets the actions included in the map.
    /// </summary>
    [SerializableProperty]
    public InputActionDefinition[] actions { get; set; } = [];
}
