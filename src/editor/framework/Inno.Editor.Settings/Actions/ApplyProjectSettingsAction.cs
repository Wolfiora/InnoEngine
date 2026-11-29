using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

[EditorAction(
    SettingsActionIDs.C_APPLY_PROJECT,
    transactional = true,
    description = "Applies edited project settings."
)]
internal sealed class ApplyProjectSettingsAction(ProjectSettingsEditor settings) : EditorArgumentAction<ProjectSettingsEdit>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<ProjectSettingsEdit> context)
        => settings.QueryEdit(context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<ProjectSettingsEdit> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return settings.ApplyEdit(context.argument);
    }
}
