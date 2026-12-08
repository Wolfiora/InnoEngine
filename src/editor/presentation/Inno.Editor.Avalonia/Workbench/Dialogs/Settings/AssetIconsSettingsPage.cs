using Inno.Editor.Settings;

namespace Inno.Editor.Avalonia;

[EditorSettingPath("Editor/Appearance/Asset Icons")]
internal sealed class AssetIconsSettingsPage : EditorSetting
{
    /// <inheritdoc/>
    public override string description => "Choose the icon used for each asset type in File.";
}
