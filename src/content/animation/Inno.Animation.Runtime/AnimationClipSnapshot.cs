using System.Linq;

namespace Inno.Animation.Runtime;

internal sealed class AnimationClipSnapshot
{
    private AnimationClipSnapshot(AnimationClipAsset clip)
    {
        this.duration = clip.duration;
        this.tracks = clip.tracks.Select(CaptureTrack).ToArray();
        this.events = clip.events.Select(CaptureMarker).ToArray();
    }

    internal float duration { get; }

    internal AnimationTrack[] tracks { get; }

    internal AnimationEventMarker[] events { get; }

    internal static AnimationClipSnapshot Capture(AnimationClipAsset clip) => new(clip);

    internal static AnimationTrack CaptureTrack(AnimationTrack track) => new(track.bindingId, track.keyframes);

    internal static AnimationEventMarker CaptureMarker(AnimationEventMarker marker)
        => new()
    {
        time = marker.time,
        eventId = marker.eventId,
        payload = marker.payload.ToArray()
    };
}
