using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, description = "Opens another project in an independent Editor and keeps the current project open.")]
[EditorMenu(ID, "editor/main-menu", "File/Open Project in New Window...", order: 21)]
internal sealed class AvaloniaOpenProjectWindowAction(AvaloniaProjectPicker projects) : EditorAction
{
    internal const string ID = "editor/open-project-in-new-window";

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context) => projects.availability;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        projects.Pick(validateClose: null);
        return EditorActionResult.Success();
    }
}
