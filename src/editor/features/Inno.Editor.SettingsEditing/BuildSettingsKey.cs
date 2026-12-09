namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Identifies an editable field in the project’s Build Settings.
/// </summary>
public enum BuildSettingsKey
{
    /// <summary>
    /// Edits the product name setting.
    /// </summary>
    GameProductName,
    /// <summary>
    /// Edits the persistent data path setting.
    /// </summary>
    GamePersistentDataPath,
    /// <summary>
    /// Edits the startup scene setting.
    /// </summary>
    GameStartupScene,
    /// <summary>
    /// Edits the window width setting.
    /// </summary>
    GameWindowWidth,
    /// <summary>
    /// Edits the window height setting.
    /// </summary>
    GameWindowHeight,
    /// <summary>
    /// Edits the target setting.
    /// </summary>
    GameTarget,
    /// <summary>
    /// Edits the managed deployment setting.
    /// </summary>
    GameManagedDeployment,
    /// <summary>
    /// Edits the output directory setting.
    /// </summary>
    GameOutputDirectory,
    /// <summary>
    /// Edits the display name setting.
    /// </summary>
    PluginDisplayName,
    /// <summary>
    /// Edits the output path setting.
    /// </summary>
    PluginOutputPath,
    /// <summary>
    /// Edits the include plugin dependencies setting.
    /// </summary>
    IncludePluginDependencies
}
