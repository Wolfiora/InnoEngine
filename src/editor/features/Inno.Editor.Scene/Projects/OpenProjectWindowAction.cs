using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("project/open-window", description = "Opens a project directory in a separate window.")]
internal sealed class OpenProjectWindowAction(ProjectCommands projects) : EditorArgumentAction<string>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => projects.Open(context.argument, close: false, context.cancellationToken);
}
