using System;
using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

internal sealed class PlayScenePoint : ISerializable
{
    /// <summary>
    /// The active session reported by play-mode/state.
    /// </summary>
    [SerializableProperty]
    public Guid sessionID { get; set; }

    /// <summary>
    /// The worker generation that owns the visible Scene image.
    /// </summary>
    [SerializableProperty]
    public long generation { get; set; }

    /// <summary>
    /// The visible worker surface epoch from rendering/viewports.
    /// </summary>
    [SerializableProperty]
    public ulong resourceEpoch { get; set; }

    /// <summary>
    /// The published image sequence within the surface epoch.
    /// </summary>
    [SerializableProperty]
    public ulong sequence { get; set; }

    /// <summary>
    /// Normalized X coordinate on the published Scene image.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; }

    /// <summary>
    /// Normalized Y coordinate on the published Scene image.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; }
}
