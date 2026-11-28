using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.overload")]
public sealed class OverloadedTextAction : EditorArgumentAction<string>
{
    protected override EditorActionResult Execute(EditorActionArgumentContext<string> context)
        => EditorActionResult.Failure(EditorActionStatus.Unavailable, "text implementation");
}
