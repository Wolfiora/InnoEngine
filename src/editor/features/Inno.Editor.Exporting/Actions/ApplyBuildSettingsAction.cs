using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

[EditorAction(BuildSettingsActionIDs.C_APPLY, transactional = true)]
internal sealed class ApplyBuildSettingsAction(BuildSettingsEdits settings) : EditorArgumentAction<BuildSettingsEdit>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<BuildSettingsEdit> context)
        => context.argument.value is not null && context.argument.expectedDocument is { Length: > 0 }
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "Build defaults require a value and captured document.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<BuildSettingsEdit> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        return settings.Apply(context.argument);
    }
}
