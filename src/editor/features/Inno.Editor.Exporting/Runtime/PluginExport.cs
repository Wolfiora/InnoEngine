using Inno.Core.Serialization;

namespace Inno.Editor.Exporting;

internal sealed class PluginExport : ISerializable
{
    /// <summary>
    /// Display name of the packaged plugin.
    /// </summary>
    [SerializableProperty]
    public string displayName { get; set; } = string.Empty;

    /// <summary>
    /// Package destination, absolute or relative to the project.
    /// </summary>
    [SerializableProperty]
    public string outputPath { get; set; } = string.Empty;

    /// <summary>
    /// Plugin identifiers required by the package.
    /// </summary>
    [SerializableProperty]
    public string[] dependencies { get; set; } = [];

    /// <summary>
    /// Whether to include the selected dependencies in the package.
    /// </summary>
    [SerializableProperty]
    public bool includeDependencies { get; set; }
}
