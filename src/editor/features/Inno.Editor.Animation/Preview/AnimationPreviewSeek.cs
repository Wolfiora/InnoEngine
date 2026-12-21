using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Animation;

internal sealed class AnimationPreviewSeek : ISerializable
{
    /// <summary>
    /// The preview returned by animation/preview-start on this connection.
    /// </summary>
    [SerializableProperty]
    public Guid previewID { get; set; }

    /// <summary>
    /// Position in seconds from the beginning of the motion.
    /// </summary>
    [SerializableProperty]
    public double seconds { get; set; }
}
