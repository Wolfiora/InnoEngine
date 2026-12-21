using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Animation;

internal sealed class AnimationPreviewStart : ISerializable
{
    /// <summary>
    /// The persistent animation asset identity.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// The current draft revision, or empty to read a closed imported asset.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Clip or blend tree identity, or empty to run the controller.
    /// </summary>
    [SerializableProperty]
    public Guid motionID { get; set; }

    /// <summary>
    /// Playback rate for a blend tree.
    /// </summary>
    [SerializableProperty]
    public float speed { get; set; } = 1f;
}
