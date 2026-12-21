using System;
using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

internal sealed class PlaySceneNavigation : ISerializable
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
    /// Horizontal displacement relative to viewport height.
    /// </summary>
    [SerializableProperty]
    public float panX { get; set; }

    /// <summary>
    /// Vertical displacement relative to viewport height.
    /// </summary>
    [SerializableProperty]
    public float panY { get; set; }

    /// <summary>
    /// Signed wheel steps applied at the anchor.
    /// </summary>
    [SerializableProperty]
    public float zoom { get; set; }

    /// <summary>
    /// Horizontal zoom anchor between zero and one.
    /// </summary>
    [SerializableProperty]
    public float anchorX { get; set; } = 0.5f;

    /// <summary>
    /// Vertical zoom anchor between zero and one.
    /// </summary>
    [SerializableProperty]
    public float anchorY { get; set; } = 0.5f;

    /// <summary>
    /// Whether to focus the active Play selection.
    /// </summary>
    [SerializableProperty]
    public bool frameSelection { get; set; }
}
