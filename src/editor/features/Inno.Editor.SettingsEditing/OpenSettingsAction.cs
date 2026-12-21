using Inno.Editor.Interactions;

namespace Inno.Editor.SettingsEditing;

[EditorAction(SettingsInteractionIDs.OPEN, presentationOnly = true, description = "Opens the Settings window.")]
[EditorMenu(SettingsInteractionIDs.OPEN, SettingsInteractionIDs.MAIN_MENU_AREA, "Edit/Settings...", order: 1000)]
internal sealed class OpenSettingsAction(SettingsWindowModule window) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => window.canOpen ? EditorActionAvailability.available : EditorActionAvailability.Unavailable(window.unavailableReason!);

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        window.Open();
        return EditorActionResult.Success();
    }
}
