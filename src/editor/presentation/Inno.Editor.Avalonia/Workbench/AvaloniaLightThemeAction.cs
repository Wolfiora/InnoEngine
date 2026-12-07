using Avalonia;
using Avalonia.Styling;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorAction(C_ID, description = "Switches the Editor presentation between light and dark themes.")]
[EditorMenu(C_ID, "editor/main-menu", "View/Appearance/Light")]
internal sealed class AvaloniaLightThemeAction : EditorAction
{
    internal const string C_ID = "editor/appearance/light-theme";

    internal static bool isLight => Application.Current?.RequestedThemeVariant == ThemeVariant.Light;

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => Application.Current is not null
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The desktop presentation is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext context) => new(isChecked: isLight);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        Application app = Application.Current!;
        app.RequestedThemeVariant = isLight ? ThemeVariant.Dark : ThemeVariant.Light;
        return EditorActionResult.Success();
    }
}
