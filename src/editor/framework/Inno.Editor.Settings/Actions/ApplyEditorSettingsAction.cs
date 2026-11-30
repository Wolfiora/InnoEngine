using Inno.Editor.Interactions;

namespace Inno.Editor.Settings;

[EditorAction(
    SettingsActionIDs.C_APPLY_EDITOR,
    transactional = true,
    description = "Applies edited Editor preferences."
)]
internal sealed class ApplyEditorSettingsAction(EditorSettings settings) : EditorArgumentAction<EditorSettingsEdit>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<EditorSettingsEdit> context)
        => settings.QueryEdit(context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<EditorSettingsEdit> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return settings.ApplyEdit(context.argument);
    }
}
