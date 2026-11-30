using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Requests a PNG copy of an owned preview's latest rendered output.
/// </summary>
public sealed class EditorPreviewCapture : ISerializable
{
    /// <summary>
    /// Gets or sets the absolute destination path, which must end in <c>.png</c>; an existing file is replaced.
    /// </summary>
    [SerializableProperty]
    public string path { get; set; } = string.Empty;
}
