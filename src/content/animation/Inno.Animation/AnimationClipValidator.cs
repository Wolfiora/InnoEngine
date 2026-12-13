using System;
using System.Collections.Generic;

namespace Inno.Animation;

internal sealed class AnimationClipValidator
{
    internal void Validate(
        float duration,
        AnimationTrack[] tracks,
        AnimationEventMarker[] events,
        HashSet<string> bindings
    ) {
        if (!float.IsFinite(duration) || duration <= 0f)
        {
            throw new InvalidOperationException("An animation clip requires a positive finite duration.");
        }
        if (tracks is null || events is null)
        {
            throw new InvalidOperationException("Animation clip collections cannot be null.");
        }
        for (int index = 0; index < tracks.Length; index++)
        {
            AnimationTrack track = tracks[index]
                                   ?? throw new InvalidOperationException("Animation clip tracks cannot contain null entries.");
            track.Validate(duration);
            if (!bindings.Add(track.bindingId))
            {
                throw new InvalidOperationException($"Animation binding '{track.bindingId}' is duplicated.");
            }
        }
        float previous = -1f;
        for (int index = 0; index < events.Length; index++)
        {
            AnimationEventMarker marker = events[index]
                                          ?? throw new InvalidOperationException("Animation clip events cannot contain null entries.");
            if (!float.IsFinite(marker.time) || marker.time < previous || marker.time > duration)
            {
                throw new InvalidOperationException("Animation clip event markers must be ordered within its duration.");
            }
            if (string.IsNullOrWhiteSpace(marker.eventId))
            {
                throw new InvalidOperationException("Animation event markers require stable event identifiers.");
            }
            marker.payload ??= [];
            previous = marker.time;
        }
    }
}
