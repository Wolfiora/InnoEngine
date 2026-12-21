using System;
using Inno.Animation;
using Inno.Core.Serialization;

namespace Inno.Editor.Animation;

internal sealed class AnimationPreviewParameter : ISerializable
{
    /// <summary>
    /// The preview returned by animation/preview-start on this connection.
    /// </summary>
    [SerializableProperty]
    public Guid previewID { get; set; }

    /// <summary>
    /// The controller parameter and its replacement value.
    /// </summary>
    [SerializableProperty]
    public AnimationParameter parameter { get; set; }
}
