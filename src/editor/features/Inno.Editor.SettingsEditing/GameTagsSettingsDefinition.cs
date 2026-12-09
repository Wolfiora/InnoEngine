using Inno.Core.Settings;
using Inno.Editor.Settings;
using Inno.Scene;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Scene/Tags")]
internal sealed class GameTagsSettingsDefinition : ProjectSettingEditor<GameTagCatalog>
{
    /// <inheritdoc/>
    public override string section => "Definitions";

    /// <inheritdoc/>
    public override string description => "Define the project-wide runtime tags that scenes and Plugins may assign to GameObjects.";
}
