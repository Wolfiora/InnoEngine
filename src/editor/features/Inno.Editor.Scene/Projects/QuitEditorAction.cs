using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("editor/quit", description = "Requests shutdown after checking the workspace for unsaved changes.")]
internal sealed class QuitEditorAction(ProjectCommands projects) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context) => projects.Quit();
}
