using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorQuery("build/settings", description = "Captures build defaults and their current document baseline.")]
internal sealed class BuildSettingsQuery(BuildSettingsEdits edits) : EditorQuery<BuildSettingsEdit>
{
    /// <inheritdoc/>
    protected override BuildSettingsEdit Capture(EditorQueryContext context)
        => edits.Capture();
}
