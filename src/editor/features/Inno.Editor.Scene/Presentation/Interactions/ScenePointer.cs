using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

internal sealed class ScenePointer : ISerializable
{
    /// <summary>
    /// The viewport identifier from rendering/viewports.
    /// </summary>
    [SerializableProperty]
    public string viewportID { get; set; } = string.Empty;

    /// <summary>
    /// Horizontal position in logical viewport units.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; }

    /// <summary>
    /// Vertical position in logical viewport units.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; }
}
