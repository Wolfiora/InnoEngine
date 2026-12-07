using Inno.Core.Settings;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

[ProjectSettingPath("Project/Identity/Project ID")]
internal sealed class ProjectIdentitySettingsDefinition : ProjectSettingEditor<ProjectIdentitySettings>
{
    /// <inheritdoc/>
    public override string section => "Identity";

    /// <inheritdoc/>
    public override string description => "Defines the project namespace. Project-owned IDs are resolved as projectId.name at runtime.";
}
