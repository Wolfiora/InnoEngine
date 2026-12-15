using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Describes where addressed objects move without retaining scene objects or presentation drop targets.
/// </summary>
/// <remarks>
/// The final explicit action target is the exact destination. All preceding targets are the moved objects in order.
/// </remarks>
public sealed class SceneObjectMove : ISerializable
{
    /// <summary>
    /// Gets or sets how the destination row should be interpreted.
    /// </summary>
    [SerializableProperty]
    public ScenePlacement placement { get; set; }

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

    /// <summary>
    /// Gets or sets one source hierarchy per moved object in action target order, excluding the destination.
    /// Null resolves the sources at execution time. Drag gestures capture these values at pointer press.
    /// </summary>
    [SerializableProperty]
    public SceneMoveSource[]? expectedSources { get; set; }
}
