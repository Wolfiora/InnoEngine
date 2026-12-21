using Inno.Core.Serialization;

namespace Inno.Editor.Exporting;

internal sealed class GameExport : ISerializable
{
    /// <summary>
    /// The product name used in the exported application.
    /// </summary>
    [SerializableProperty]
    public string productName { get; set; } = string.Empty;

    /// <summary>
    /// Export directory, absolute or relative to the project.
    /// </summary>
    [SerializableProperty]
    public string outputDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Optional lowercase portable folder names separated by '/'. An empty path uses the application ID.
    /// </summary>
    [SerializableProperty]
    public string persistentDataPath { get; set; } = string.Empty;

    /// <summary>
    /// Project path of the initial scene.
    /// </summary>
    [SerializableProperty]
    public string startupScene { get; set; } = string.Empty;

    /// <summary>
    /// A build target returned by export/options.
    /// </summary>
    [SerializableProperty]
    public string target { get; set; } = string.Empty;

    /// <summary>
    /// Managed deployment identifier, or empty for the target default.
    /// </summary>
    [SerializableProperty]
    public string deployment { get; set; } = string.Empty;

    /// <summary>
    /// Initial window width in pixels.
    /// </summary>
    [SerializableProperty]
    public int windowWidth { get; set; } = 1280;

    /// <summary>
    /// Initial window height in pixels.
    /// </summary>
    [SerializableProperty]
    public int windowHeight { get; set; } = 720;
}
