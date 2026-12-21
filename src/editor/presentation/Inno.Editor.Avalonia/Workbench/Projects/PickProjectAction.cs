using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, presentationOnly = true, description = "Displays the desktop project directory picker.")]
[EditorMenu(ID, "editor/main-menu", "File/Open Project...", order: 20)]
internal sealed class PickProjectAction(AvaloniaProjectPicker projects) : EditorAction
{
    internal const string ID = "view/pick-project";

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context) => projects.availability;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        projects.Pick(newWindow: false);
        return EditorActionResult.Success();
    }
}
