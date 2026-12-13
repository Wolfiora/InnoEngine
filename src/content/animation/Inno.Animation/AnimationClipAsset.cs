using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Animation;

/// <summary>
/// Represents one imported backend-neutral collection of tracks and event markers.
/// </summary>
[StableTypeID("da0df43b-f6e4-4c84-b45f-d58aa4030e6f")]
public sealed class AnimationClipAsset : AssetObject
{
    private readonly AnimationClipValidator m_validator = new();

    /// <summary>
    /// Gets or sets the positive clip duration in seconds.
    /// </summary>
    [SerializableProperty]
    public float duration { get; set; }

    /// <summary>
    /// Gets or sets the ordered backend-neutral value tracks.
    /// </summary>
    [SerializableProperty]
    public AnimationTrack[] tracks { get; set; } = [];

    /// <summary>
    /// Gets or sets ordered stable event markers.
    /// </summary>
    [SerializableProperty]
    public AnimationEventMarker[] events { get; set; } = [];

    /// <summary>
    /// Validates the complete clip contract before import or playback.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when duration, tracks, bindings, values, or event markers are invalid.
    /// </exception>
    public void Validate() => m_validator.Validate(duration, tracks, events, new HashSet<string>(StringComparer.Ordinal));
}
