using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Shaders;

internal sealed class ShaderPreviewSize : ISerializable
{
    /// <summary>
    /// The check returned by shader/check on this connection.
    /// </summary>
    [SerializableProperty]
    public Guid checkID { get; set; }

    /// <summary>
    /// Requested preview width in device pixels.
    /// </summary>
    [SerializableProperty]
    public int width { get; set; }

    /// <summary>
    /// Requested preview height in device pixels.
    /// </summary>
    [SerializableProperty]
    public int height { get; set; }
}
