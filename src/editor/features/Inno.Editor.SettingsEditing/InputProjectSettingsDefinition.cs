using Inno.Editor.Settings;
using Inno.Input;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Player/Input")]
internal sealed class InputProjectSettingsDefinition : ProjectSettingEditor<InputProjectSettings>
{
    public override string section => "Actions";

    public override string description => "Selects the action profile for new Game View, Preview and Player sessions.";
}
