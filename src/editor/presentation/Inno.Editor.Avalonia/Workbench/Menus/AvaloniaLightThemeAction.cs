using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, presentationOnly = true, description = "Switches the Editor presentation between light and dark themes.")]
[EditorMenu(ID, "editor/main-menu", "View/Appearance/Light")]
internal sealed class AvaloniaLightThemeAction(
    AvaloniaTheme theme,
    IEditorInteractionHost interactions
) : EditorAction
{
    internal const string ID = "view/toggle-light-theme";

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => theme.available
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The desktop presentation is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context) => new(isChecked: theme.isLight);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!interactions.TryGetModule(out EditorSettings? settings) || settings is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Editor settings are unavailable.");
        }
        EditorSettingObject value = settings.Get(LightThemeSetting.PATH);
        value.SetAsBoolean("value", !value.GetAsBoolean("value"));
        var edit = new EditorSettingsEdit
        {
            revision = settings.revision,
            catalogRevision = settings.catalogRevision,
            values = { [LightThemeSetting.PATH] = value }
        };
        return interactions.Execute(interactions.CreateRequest(SettingsActionIDs.APPLY_EDITOR, edit));
    }
}
