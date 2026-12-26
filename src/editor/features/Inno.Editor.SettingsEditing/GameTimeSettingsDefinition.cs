using Inno.Editor.Settings;
using Inno.Runtime;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Player/Time")]
internal sealed class GameTimeSettingsDefinition : ProjectSettingEditor<GameTimeSettings>
{
    /// <inheritdoc/>
    public override string section => "Frame Rate";

    /// <inheritdoc/>
    public override string description => "Sets Update and fixed rates for the next Play session or Player build.";
}
