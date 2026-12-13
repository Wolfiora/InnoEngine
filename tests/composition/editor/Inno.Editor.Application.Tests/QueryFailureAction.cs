using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests/query-failure")]
public sealed class QueryFailureAction : EditorAction
{
    protected override EditorActionAvailability Query(EditorActionContext context) => new EditorActionAvailability();

    protected override EditorActionResult Execute(EditorActionContext context)
        => new EditorActionResult(EditorActionStatus.Failed, "Expected query fixture failure.");
}
