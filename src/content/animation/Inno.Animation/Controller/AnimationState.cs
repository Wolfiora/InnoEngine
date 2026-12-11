using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Describes one node in the animation state graph.
/// </summary>
public struct AnimationState
{
    /// <summary>
    /// Creates an unassigned state with a new identity and normal playback speed.
    /// </summary>
    public AnimationState() {}

    /// <summary>
    /// Gets or sets the state identity used by transitions.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    [SerializableProperty]
    public string name { get; set; } = "State";

    /// <summary>
    /// Gets or sets the embedded motion or blend tree identity, or empty for an unassigned state.
    /// </summary>
    [SerializableProperty]
    public Guid motionID { get; set; }

    /// <summary>
    /// Gets or sets the horizontal graph coordinate.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; }

    /// <summary>
    /// Gets or sets the vertical graph coordinate.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; }

    /// <summary>
    /// Gets or sets the nonnegative playback speed multiplier.
    /// </summary>
    [SerializableProperty]
    public float speed { get; set; } = 1f;

    /// <summary>
    /// Gets or sets the custom graph accent as packed ARGB, or null for the editor's automatic color.
    /// </summary>
    [SerializableProperty]
    public uint? color { get; set; }
}
