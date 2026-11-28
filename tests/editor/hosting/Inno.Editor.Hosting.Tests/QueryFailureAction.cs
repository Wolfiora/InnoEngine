using Inno.Editor.Interactions;

namespace Inno.Editor.Hosting.Tests;

[EditorAction("tests/query-failure")]
public sealed class QueryFailureAction : EditorAction
{
    protected override EditorActionState Query(EditorActionContext context) => EditorActionState.enabled;

    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.Failure(EditorActionStatus.Failed, "Expected query fixture failure.");
}
