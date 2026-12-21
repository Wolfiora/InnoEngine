using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, presentationOnly = true, description = "Displays the desktop project directory picker.")]
[EditorMenu(ID, "editor/main-menu", "File/Open Project in New Window...", order: 21)]
internal sealed class PickProjectWindowAction(AvaloniaProjectPicker projects) : EditorAction
{
    internal const string ID = "view/pick-project-window";

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context) => projects.availability;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        projects.Pick(newWindow: true);
        return EditorActionResult.Success();
    }
}
