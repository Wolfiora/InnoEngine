namespace Inno.Editor.Shaders;

/// <summary>
/// Stores a caller-owned Shader layout group in neutral graph metadata.
/// </summary>
public struct ShaderGraphGroup
{
    /// <summary>
    /// Identifies the native metadata slot for Shader visual groups.
    /// </summary>
    public const string C_METADATA_KEY = "inno.editor.shader.groups";

    /// <summary>
    /// Gets or sets the stable identity used to reference this value across subsystem boundaries.
    /// </summary>
    public string id { get; set; }

    /// <summary>
    /// Gets or sets the title text used by the current instance.
    /// </summary>
    public string title { get; set; }

    /// <summary>
    /// Gets or sets graph nodes affected by this organization action.
    /// </summary>
    public string[] nodes { get; set; }
}
