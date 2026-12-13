namespace Inno.Core.Settings;

/// <summary>
/// Defines the canonical project-root names of the independent settings documents.
/// </summary>
public sealed class SettingsFileNames
{
    /// <summary>
    /// Gets the machine/editor preference document name.
    /// </summary>
    public const string EDITOR = "Settings.Editor.inno";

    /// <summary>
    /// Gets the runtime project settings document name.
    /// </summary>
    public const string PROJECT = "Settings.Project.inno";

    /// <summary>
    /// Gets the authoring build-default document name.
    /// </summary>
    public const string BUILD = "Settings.Build.inno";

    private SettingsFileNames() {}
}
