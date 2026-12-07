using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Defines the Editor vertical synchronization preference.
/// </summary>
[EditorSettingPath(C_PATH, order: 10)]
public sealed class VerticalSyncSetting : EditorSetting
{
    internal const string C_PATH = "Editor/Rendering/Vertical Sync";

    /// <summary>
    /// Gets a new value initialized to this setting's canonical default state.
    /// </summary>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var result = new EditorSettingObject();
            Set(result, false);
            return result;
        }
    }

    /// <summary>
    /// Gets the presentation section that groups this setting.
    /// </summary>
    public override string section => "Frame Rate";

    /// <summary>
    /// Gets the user-facing explanation of this feature or setting.
    /// </summary>
    public override string description => "Synchronize presentation to the display refresh rate. Disable to allow higher frame rates.";

    /// <summary>
    /// Gets the vertical synchronization preference from a settings value.
    /// </summary>
    /// <param name="setting">
    /// The value to read.
    /// </param>
    /// <returns>
    /// Whether vertical synchronization is enabled.
    /// </returns>
    public static bool Get(EditorSettingObject setting) => setting.GetAsBoolean("enabled", false);

    /// <summary>
    /// Sets the vertical synchronization preference in a staged settings value.
    /// </summary>
    /// <param name="setting">
    /// The staged value.
    /// </param>
    /// <param name="enabled">
    /// Whether vertical synchronization is enabled.
    /// </param>
    public static void Set(
        EditorSettingObject setting,
        bool enabled
    ) => setting.SetAsBoolean("enabled", enabled);
}
