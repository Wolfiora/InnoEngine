using System.Collections.Generic;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

[EditorQuery("settings/project", description = "Reads a project setting with its current owner and revision.")]
internal sealed class ProjectSettingsQuery(ProjectSettingsEditor settings) : EditorQuery<string, ProjectSettingsEdit>
{
    /// <inheritdoc/>
    protected override ProjectSettingsEdit Capture(EditorQueryContext<string> context)
    {
        var id = new ProjectSettingID(context.argument);
        var values = new Dictionary<ProjectSettingID, ISerializable> { [id] = settings.Get(id) };
        return settings.CaptureEdit(values, null, settings.ownerID, settings.revision);
    }
}
