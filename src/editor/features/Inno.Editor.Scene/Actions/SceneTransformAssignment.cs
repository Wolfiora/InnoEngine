using Inno.Core.Mathematics;
using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Describes the transform channels to change without retaining scene objects or mutation callbacks.
/// </summary>
/// <remarks>
/// Null channels retain their current values. The scene owner revalidates the target and parent invertibility on execution.
/// Local values and incoming references remain governed by the existing scene history and identity rules.
/// </remarks>
public sealed class SceneTransformAssignment : ISerializable
{
    /// <summary>
    /// Gets or sets whether supplied values are world coordinates; false uses the current parent's local coordinates.
    /// </summary>
    [SerializableProperty]
    public bool worldSpace { get; set; }

    /// <summary>
    /// Gets or sets a finite translation, or null to retain the current translation.
    /// </summary>
    [SerializableProperty]
    public Vector3? position { get; set; }

    /// <summary>
    /// Gets or sets a finite nonzero quaternion, normalized by Transform, or null to retain the current rotation.
    /// </summary>
    [SerializableProperty]
    public Quaternion? rotation { get; set; }

    /// <summary>
    /// Gets or sets finite axis scales, or null to retain the current scale.
    /// </summary>
    [SerializableProperty]
    public Vector3? scale { get; set; }
}
