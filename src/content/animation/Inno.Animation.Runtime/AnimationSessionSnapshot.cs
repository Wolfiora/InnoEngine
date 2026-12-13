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

        [SerializableProperty]
        internal bool isController { get; set; }

        [SerializableProperty]
        internal Guid assetID { get; set; }

        [SerializableProperty]
        internal Guid defaultState { get; set; }

        [SerializableProperty]
        internal AnimationState[] states { get; set; }

        [SerializableProperty]
        internal AnimationParameter[] parameters { get; set; }

        [SerializableProperty]
        internal AnimationTransition[] transitions { get; set; }

        [SerializableProperty]
        internal AnimationBlendTree[] blendTrees { get; set; }

        [SerializableProperty]
        internal AnimationMotion[] motions { get; set; }

        [SerializableProperty]
        internal AnimationPlaybackSnapshot controller { get; set; }
    }
}
