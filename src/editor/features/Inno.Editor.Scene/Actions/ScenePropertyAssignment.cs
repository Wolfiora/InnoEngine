using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Carries a proposed serialized property assignment without retaining its target or plugin types.
/// </summary>
/// <remarks>
/// This mutable request value belongs to its caller. CreateRequest copies it through Core Serialization before queueing or sharing it.
/// Obtain encoded values through SceneEdits.CreatePropertyAssignment, or supply JSON using the property query's contract.
/// Execution revalidates the current property before changing any target.
/// </remarks>
public struct ScenePropertyAssignment : ISerializable
{
    /// <summary>
    /// Creates an empty assignment with no property or value.
    /// </summary>
    public ScenePropertyAssignment() {}

    /// <summary>
    /// Gets or sets the exact persistent property key supplied by the property query.
    /// </summary>
    [SerializableProperty]
    public string property { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the expected declared value contract; mismatches reject the operation before mutation.
    /// </summary>
    [SerializableProperty]
    public string valueContract { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an optional public scalar component, or Euler axis such as euler.x.
    /// Null replaces the whole value; a component assignment preserves every target's other components.
    /// </summary>
    [SerializableProperty]
    public string? componentName { get; set; }

    /// <summary>
    /// Gets or sets caller-owned Core Serialization bytes for the proposed value.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; set; } = [];

    /// <summary>
    /// Gets or sets structured JSON instead of data. Exactly one representation is required.
    /// Scene and asset references use tokens returned by the owning SceneQueries property capture.
    /// </summary>
    [SerializableProperty]
    public string? json { get; set; }
}
