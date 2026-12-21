using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("project/open", description = "Opens a project directory before closing the current workspace.")]
internal sealed class OpenProjectAction(ProjectCommands projects) : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => projects.Open(context.argument, close: true, context.cancellationToken);
}
