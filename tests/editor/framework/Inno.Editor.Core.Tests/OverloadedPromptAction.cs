using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.overload", priority: 100)]
public sealed class OverloadedPromptAction : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.Failure(EditorActionStatus.Unavailable, "prompt implementation");
}
