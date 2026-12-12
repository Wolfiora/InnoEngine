using Inno.Core.Serialization;

namespace Inno.Input;

/// <summary>
/// Describes a named action and its authored binding slots.
/// </summary>
public struct InputActionDefinition : ISerializable
{
    /// <summary>
    /// Creates an unassigned Button action. Assign a stable ID before saving the profile.
    /// </summary>
    public InputActionDefinition() {}

    /// <summary>
    /// Gets or sets the stable, case-sensitive action ID, unique across the profile.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the expected output shape.
    /// </summary>
    [SerializableProperty]
    public InputActionKind kind { get; set; }

    /// <summary>
    /// Gets or sets the binding slots in evaluation order.
    /// </summary>
    [SerializableProperty]
    public InputActionBinding[] bindings { get; set; } = [];
}
