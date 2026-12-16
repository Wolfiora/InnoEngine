using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Stores immutable options used to begin one animation playback.
/// </summary>
public struct AnimationPlayOptions
{
    /// <summary>
    /// Gets the default playback options.
    /// </summary>
    public static AnimationPlayOptions defaultValue
        => new()
    {
        speed = 1f,
        weight = 1f,
        layer = 0,
        clock = AnimationClock.Scaled
    };

    /// <summary>
    /// Gets or sets the non-negative playback speed multiplier.
    /// </summary>
    [SerializableProperty]
    public float speed { get; set; }

    /// <summary>
    /// Gets or sets the finite blend weight in the inclusive zero-to-one range.
    /// </summary>
    [SerializableProperty]
    public float weight { get; set; }

    /// <summary>
    /// Gets or sets the deterministic blend layer.
    /// </summary>
    /// <remarks>
    /// The highest layer supplying a binding wins. Numeric samples of the same kind blend by weight.
    /// On the same layer an extension sample takes precedence over numeric samples. Extension samples select
    /// the highest-weight instance, with ties retaining the first slot in the frame batch.
    /// </remarks>
    [SerializableProperty]
    public int layer { get; set; }

    /// <summary>
    /// Gets or sets whether a standalone clip repeats after its duration.
    /// </summary>
    /// <remarks>
    /// Controllers use each authored motion's loop setting and remain live for future transitions until stopped.
    /// </remarks>
    [SerializableProperty]
    public bool loop { get; set; }

    /// <summary>
    /// Gets or sets the session clock used by the playback.
    /// </summary>
    [SerializableProperty]
    public AnimationClock clock { get; set; }
}
