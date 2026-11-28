using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.overload")]
public sealed class OverloadedNumberAction : EditorArgumentAction<int>
{
    protected override EditorActionResult Execute(EditorActionArgumentContext<int> context)
        => EditorActionResult.Failure(EditorActionStatus.Unavailable, "number implementation");
}
