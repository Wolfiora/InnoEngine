using Inno.Editor.Settings;

namespace Inno.Editor.Avalonia;

[EditorSettingPath("Editor/Appearance/Asset Icons")]
internal sealed class AssetIconsSettingsPage : EditorSetting
{
    /// <inheritdoc/>
    public override string description
        => "Choose type icons for File, Hierarchy and Inspector. SceneAsset also sets the icon for an open scene.";
}
