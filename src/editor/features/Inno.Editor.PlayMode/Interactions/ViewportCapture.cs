using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

internal sealed class ViewportCapture : ISerializable
{
    /// <summary>
    /// The viewport identifier from rendering/viewports.
    /// </summary>
    [SerializableProperty]
    public string viewportID { get; set; } = string.Empty;

    /// <summary>
    /// Absolute destination for the PNG image.
    /// </summary>
    [SerializableProperty]
    public string path { get; set; } = string.Empty;
}
