using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, description = "Switches the Editor presentation between light and dark themes.")]
[EditorMenu(ID, "editor/main-menu", "View/Appearance/Light")]
internal sealed class AvaloniaLightThemeAction(AvaloniaTheme theme) : EditorAction
{
    internal const string ID = "editor/appearance/light-theme";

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
        theme.isLight = !theme.isLight;
        return EditorActionResult.Success();
    }
}
