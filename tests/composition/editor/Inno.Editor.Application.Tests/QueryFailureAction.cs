using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests/query-failure")]
public sealed class QueryFailureAction : EditorAction
{
    protected override EditorActionAvailability Query(EditorActionContext context) => EditorActionAvailability.available;

    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.Failure(EditorActionStatus.Failed, "Expected query fixture failure.");
}
