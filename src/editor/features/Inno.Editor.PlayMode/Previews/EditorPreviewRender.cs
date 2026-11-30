using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Requests an owned preview output through the host's existing viewport contributors.
/// </summary>
public sealed class EditorPreviewRender : ISerializable
{
    /// <summary>
    /// Gets or sets the requested physical width, between one and 4096 pixels.
    /// </summary>
    [SerializableProperty]
    public int pixelWidth { get; set; } = 640;

    /// <summary>
    /// Gets or sets the requested physical height, between one and 4096 pixels.
    /// </summary>
    [SerializableProperty]
    public int pixelHeight { get; set; } = 360;
}
