using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Defines one embedded motion with property tracks and discrete extension tracks.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationMotion : ISerializable
{
    private readonly AnimationClipValidator m_validator = new();

    private readonly AnimationSampling m_animationSampling = new();

    /// <summary>
    /// Gets or sets the stable motion identity used by states and blend trees.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the display name.
    /// </summary>
    [SerializableProperty]
    public string name { get; set; } = "Clip";

    /// <summary>
    /// Gets or sets the positive number of authored frames per second.
    /// </summary>
    [SerializableProperty]
    public int sampleRate { get; set; } = 24;

    /// <summary>
    /// Gets or sets the positive frame count of the motion.
    /// </summary>
    [SerializableProperty]
    public int frameCount { get; set; } = 24;

    /// <summary>
    /// Gets or sets whether playback wraps at the end of this motion.
    /// </summary>
    [SerializableProperty]
    public bool loop { get; set; } = true;

    /// <summary>
    /// Gets or sets the numeric and transform property tracks.
    /// </summary>
    [SerializableProperty]
    public AnimationTrack[] tracks { get; set; } = [];

    /// <summary>
    /// Gets or sets the provider-owned tracks whose values are held between frames.
    /// </summary>
    [SerializableProperty]
    public AnimationExtensionTrack[] extensionTracks { get; set; } = [];

    /// <summary>
    /// Gets or sets the event markers played by the motion's property clip.
    /// </summary>
    [SerializableProperty]
    public AnimationEventMarker[] events { get; set; } = [];

    /// <summary>
    /// Gets the duration in seconds when the frame count and sample rate are valid.
    /// </summary>
    public double duration => (double)frameCount / sampleRate;

    /// <summary>
    /// Converts an elapsed playback time to a frame in the motion.
    /// </summary>
    /// <param name="seconds">
    /// The elapsed time since playback entered the motion.
    /// </param>
    /// <returns>
    /// A frame within the motion, according to its looping rule.
    /// </returns>
    public int FrameAt(double seconds) => (int)Math.Min(frameCount - 1, LocalTime(seconds) * sampleRate);

    /// <summary>
    /// Samples a numeric binding directly using this motion's clip clock.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding identity to sample.
    /// </param>
    /// <param name="seconds">
    /// Elapsed time since the motion started.
    /// </param>
    /// <param name="value">
    /// Receives the interpolated numeric value for the binding.
    /// </param>
    /// <returns>
    /// Whether the motion has the requested numeric binding.
    /// </returns>
    public bool TrySampleValue(
        string bindingID,
        double seconds,
        out AnimationValue value
    ) {
        foreach (AnimationTrack track in tracks)
        {
            if (string.Equals(track.bindingId, bindingID, StringComparison.Ordinal))
            {
                value = m_animationSampling.SampleTrack(track, (float)LocalTime(seconds));
                return true;
            }
        }
        value = default;
        return false;
    }

    /// <summary>
    /// Samples an extension binding directly using this motion's clip clock.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding identity to sample.
    /// </param>
    /// <param name="seconds">
    /// Elapsed time since the motion started.
    /// </param>
    /// <param name="key">
    /// Receives the held key, or null before the first key.
    /// </param>
    /// <returns>
    /// Whether the motion has the requested extension binding.
    /// </returns>
    public bool TrySampleExtension(
        string bindingID,
        double seconds,
        out AnimationExtensionKey? key
    ) {
        bool found = TrySampleExtensionSegment(bindingID, seconds, out AnimationExtensionSegment segment);
        key = segment.left;
        return found;
    }

    /// <summary>
    /// Samples an extension interval using this motion's fractional clip clock.
    /// </summary>
    /// <param name="bindingID">
    /// The stable binding identity to sample.
    /// </param>
    /// <param name="seconds">
    /// Elapsed time since the motion started.
    /// </param>
    /// <param name="segment">
    /// Receives the consecutive keys and the progress between them.
    /// </param>
    /// <returns>
    /// Whether the motion has the requested extension binding.
    /// </returns>
    public bool TrySampleExtensionSegment(
        string bindingID,
        double seconds,
        out AnimationExtensionSegment segment
    ) {
        foreach (AnimationExtensionTrack track in extensionTracks)
        {
            if (string.Equals(track.bindingId, bindingID, StringComparison.Ordinal))
            {
                segment = track.SampleSegment(LocalTime(seconds) * sampleRate);
                return true;
            }
        }
        segment = default;
        return false;
    }

    internal void Validate()
    {
        if (sampleRate <= 0 || frameCount <= 0 || extensionTracks is null)
        {
            throw new InvalidOperationException("An animation motion requires a positive length and sample rate and a track collection.");
        }
        var bindings = new HashSet<string>(StringComparer.Ordinal);
        m_validator.Validate((float)duration, tracks, events, bindings);
        foreach (AnimationExtensionTrack track in extensionTracks)
        {
            if (track is null || string.IsNullOrWhiteSpace(track.bindingId) || !bindings.Add(track.bindingId))
            {
                throw new InvalidOperationException("Animation motion bindings must be present and unique.");
            }
            track.Validate(frameCount);
        }
    }

    private double LocalTime(double seconds)
    {
        double elapsed = double.IsFinite(seconds) ? Math.Max(0d, seconds) : 0d;
        return loop ? elapsed % duration : Math.Min(elapsed, duration);
    }
}
