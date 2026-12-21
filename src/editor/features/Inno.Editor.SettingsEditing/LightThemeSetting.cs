using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

/// <summary>
/// Controls the desktop palette independently of the window layout.
/// </summary>
[EditorSettingPath(PATH)]
public sealed class LightThemeSetting : EditorSetting
{
    /// <summary>
    /// Identifies the light palette preference in Editor settings.
    /// </summary>
    public const string PATH = "Editor/Light theme";

    /// <inheritdoc/>
    public override string section => "Appearance";

    /// <inheritdoc/>
    public override EditorSettingObject defaultValue
    {
        get
        {
            var value = new EditorSettingObject();
            value.SetAsBoolean("value", false);
            return value;
        }
    }
}
