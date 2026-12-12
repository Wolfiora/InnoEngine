using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Describes where addressed objects move without retaining scene objects or presentation drop targets.
/// </summary>
/// <remarks>
/// Identities are persistent IDs owned by the loaded destination scene. The action resolves and revalidates them on
/// execution; a stale scene or parent is reported as unavailable instead of being matched by name.
/// </remarks>
public sealed class SceneObjectMove : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent ID of the loaded destination scene.
    /// </summary>
    [SerializableProperty]
    public Guid scene { get; set; } = default;

    /// <summary>
    /// Gets or sets the persistent ID of the destination parent object, or <see cref="Guid.Empty"/> for a scene root.
    /// </summary>
    [SerializableProperty]
    public Guid parent { get; set; } = default;

    /// <summary>
    /// Gets or sets the sibling index after removing the moved roots, or null to append them.
    /// </summary>
    [SerializableProperty]
    public int? index { get; set; }

    /// <summary>
    /// Gets or sets the destination hierarchy revision observed when choosing the placement.
    /// Null computes the move against the current hierarchy.
    /// </summary>
    [SerializableProperty]
    public ulong? expectedHierarchyRevision { get; set; }
}
