using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.Settings;

[EditorAction(SettingsInteractionIDs.C_OPEN)]
[EditorMenu(SettingsInteractionIDs.C_OPEN, SettingsInteractionIDs.C_MAIN_MENU_AREA, "Edit/Settings...", order: 1000)]
internal sealed class OpenSettingsAction(SettingsWindowModule window) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext context)
        => new(true, window.canOpen, unavailableReason: window.unavailableReason);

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
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
