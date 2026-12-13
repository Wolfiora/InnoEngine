using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Detached playback state for a single controller. Restoring it requires the same asset,
/// state, transition and parameter identities. It holds no references to the source instance.
/// </summary>
public struct AnimationPlaybackSnapshot
{
    [SerializableProperty]
    internal Guid playbackID { get; set; }

    [SerializableProperty]
    internal Guid controller { get; set; }

    [SerializableProperty]
    internal Guid state { get; set; }

    [SerializableProperty]
    internal double elapsed { get; set; }

    [SerializableProperty]
    internal Guid transition { get; set; }

    [SerializableProperty]
    internal Guid destination { get; set; }

    [SerializableProperty]
    internal double transitionElapsed { get; set; }

    [SerializableProperty]
    internal double destinationElapsed { get; set; }

    [SerializableProperty]
    internal Dictionary<Guid, bool> flags { get; set; }

    [SerializableProperty]
    internal Dictionary<Guid, float> floats { get; set; }
}
