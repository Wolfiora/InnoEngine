using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Stores discrete animation values independently of the extension that interprets them.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationExtensionTrack : ISerializable
{
    /// <summary>
    /// Gets or sets the stable binding ID claimed by the extension provider.
    /// </summary>
    [SerializableProperty]
    public string bindingId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the keys, ordered by ascending frame with no duplicates.
    /// </summary>
    [SerializableProperty]
    public AnimationExtensionKey[] keys { get; set; } = [];

    /// <summary>
    /// Looks up the last key at or before a clip-local frame.
    /// </summary>
    /// <param name="frame">
    /// The zero-based frame inside the motion.
    /// </param>
    /// <returns>
    /// The held key, including an explicit clear key, or null before the first key.
    /// </returns>
    public AnimationExtensionKey? Sample(int frame) => SampleSegment(frame).left;

    /// <summary>
    /// Looks up a key interval at a fractional clip-local frame.
    /// </summary>
    /// <param name="frame">
    /// The clip-local frame, including its fractional part.
    /// </param>
    /// <returns>
    /// The active key, following key and normalized progress for the provider to interpret.
    /// </returns>
    public AnimationExtensionSegment SampleSegment(double frame)
    {
        int first = 0;
        int last = keys.Length - 1;
        while (first <= last)
        {
            int index = first + (last - first) / 2;
            if (keys[index].frame <= frame)
            {
                first = index + 1;
            }
            else
            {
                last = index - 1;
            }
        }
        AnimationExtensionKey? left = last >= 0 ? keys[last] : null;
        AnimationExtensionKey? right = first < keys.Length ? keys[first] : null;
        float progress = left is not null && right is not null
                         ? (float)((frame - left.frame) / (right.frame - left.frame))
                         : 0f;
        return new AnimationExtensionSegment(left, right, progress);
    }

    internal void Validate(int frameCount)
    {
        int previous = -1;
        var ids = new HashSet<Guid>();
        foreach (AnimationExtensionKey key in keys ?? throw new InvalidOperationException("Animation keys cannot be null."))
        {
            if (key is null || key.frame <= previous || key.frame >= frameCount || key.id == Guid.Empty || !ids.Add(key.id)
                || key.outgoingTransitionID is { } id && string.IsNullOrWhiteSpace(id)
                || (key.outgoingTransitionID is null) != (key.outgoingCurve is null)
                || key.outgoingCurve is { } curve && !curve.IsValid()
                || key.value is { } value
                   && (value.stableTypeID == Guid.Empty || value.data is not { Length: > 0 } || value.dependencies is null)
            ) {
                throw new InvalidOperationException("An extension track contains an invalid key, frame or payload type.");
            }
            previous = key.frame;
        }
    }
}
