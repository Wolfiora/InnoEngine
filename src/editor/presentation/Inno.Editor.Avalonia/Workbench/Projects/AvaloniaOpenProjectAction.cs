using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

[EditorAction(ID, description = "Opens a project in a new Editor before closing the current project.")]
[EditorMenu(ID, "editor/main-menu", "File/Open Project...", order: 20)]
internal sealed class AvaloniaOpenProjectAction(
    AvaloniaProjectPicker projects,
    IEditorSceneWorkspace scenes,
    IEditorDocumentService documents
) : EditorAction
{
    internal const string ID = "editor/open-project-picker";

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => projects.canPick
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The project picker is unavailable or already open.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (GetReason() is { } reason)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, reason);
        }
        projects.Pick(GetReason);
        return EditorActionResult.Success();
    }

    private string? GetReason()
    {
        if (!scenes.canPersist)
        {
            return "Stop Play Mode before opening another project.";
        }
        if (scenes.scenes.Any(scenes.IsDirty) || documents.documents.Any(document => document.isDirty))
        {
            return "Save open scenes and documents before opening another project.";
        }
        return null;
    }
}
