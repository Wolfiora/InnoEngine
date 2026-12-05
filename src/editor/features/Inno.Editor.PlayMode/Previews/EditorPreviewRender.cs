using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Requests an owned preview output through the host's existing viewport contributors.
/// </summary>
public sealed class EditorPreviewRender : ISerializable
{
    /// <summary>
    /// Gets or sets the requested physical width, between one and 4096 pixels.
    /// Zero uses the reference width of the project's Game presentation settings, like Game View and Players.
    /// </summary>
    [SerializableProperty]
    public int pixelWidth { get; set; }

    /// <summary>
    /// Gets or sets the requested physical height, between one and 4096 pixels.
    /// Zero uses the reference height of the project's Game presentation settings, like Game View and Players.
    /// </summary>
    [SerializableProperty]
    public int pixelHeight { get; set; }
}
