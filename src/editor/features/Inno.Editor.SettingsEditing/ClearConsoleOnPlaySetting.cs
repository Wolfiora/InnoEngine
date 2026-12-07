using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Defines whether starting Play Mode clears ordinary Editor Console logs.
/// </summary>
[EditorSettingPath(C_PATH)]
public sealed class ClearConsoleOnPlaySetting : EditorSetting
{
    internal const string C_PATH = "Editor/Diagnostics/Console/Clear on Play";

    /// <summary>
    /// Gets a new value initialized to the canonical Console retention policy.
    /// </summary>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var result = new EditorSettingObject();
            Set(result, true);
            return result;
        }
    }

    /// <summary>
    /// Gets the presentation section that groups this setting.
    /// </summary>
    public override string section => "Play Mode";

    /// <summary>
    /// Gets the user-facing explanation of this feature or setting.
    /// </summary>
    public override string description
        => "Clear ordinary Console logs when a new Play Mode request begins while retaining active diagnostics.";

    /// <summary>
    /// Gets the Console retention preference from a settings value.
    /// </summary>
    /// <param name="setting">
    /// The value to read.
    /// </param>
    /// <returns>
    /// Whether ordinary Console logs are cleared when Play Mode starts.
    /// </returns>
    public static bool Get(EditorSettingObject setting) => setting.GetAsBoolean("value", true);

    /// <summary>
    /// Sets the Console retention preference in a staged settings value.
    /// </summary>
    /// <param name="setting">
    /// The staged value.
    /// </param>
    /// <param name="enabled">
    /// Whether ordinary Console logs are cleared when Play Mode starts.
    /// </param>
    public static void Set(
        EditorSettingObject setting,
        bool enabled
    ) => setting.SetAsBoolean("value", enabled);
}
