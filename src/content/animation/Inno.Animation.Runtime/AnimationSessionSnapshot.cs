using System;
using Inno.Core.Serialization;

namespace Inno.Animation.Runtime;

/// <summary>
/// Stores active slots in sampling order without retaining live handles or target references.
/// </summary>
[GenerateSerializationConverter]
internal sealed class AnimationSessionSnapshot : ISerializable
{
    [SerializableProperty]
    internal Slot[] slots { get; set; } = [];

    internal struct Slot
    {
        [SerializableProperty]
        internal Guid playbackID { get; set; }

        [SerializableProperty]
        internal Guid targetID { get; set; }

        [SerializableProperty]
        internal bool isSamplingOnly { get; set; }

        [SerializableProperty]
        internal AnimationPlayOptions options { get; set; }

        [SerializableProperty]
        internal AnimationPlaybackState state { get; set; }

        [SerializableProperty]
        internal float time { get; set; }

        [SerializableProperty]
        internal float duration { get; set; }

        [SerializableProperty]
        internal AnimationTrack[] tracks { get; set; }

        [SerializableProperty]
        internal AnimationEventMarker[] events { get; set; }
    }
}
