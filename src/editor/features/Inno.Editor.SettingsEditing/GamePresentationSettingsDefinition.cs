using Inno.Core.Settings;
using Inno.Editor.Settings;
using Inno.Runtime;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Player/Presentation")]
internal sealed class GamePresentationSettingsDefinition : ProjectSettingEditor<GamePresentationSettings>
{
    /// <inheritdoc/>
    public override string section => "Display";

    /// <inheritdoc/>
    public override string description => "Controls the reference frame and aspect fitting used by both Game View and exported Players.";
}
