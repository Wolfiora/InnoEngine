using Inno.Editor.Settings;
using Inno.Input;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Player/Input/Action Profile")]
internal sealed class InputProjectSettingsDefinition : ProjectSettingEditor<InputProjectSettings>
{
    /// <inheritdoc/>
    public override string section => "Actions";

    /// <inheritdoc/>
    public override string description => "Selects the action profile for new Game View, Preview and Player sessions.";
}
