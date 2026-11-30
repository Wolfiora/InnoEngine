using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.ProjectTests;

[EditorQuery(
    "test/results",
    description = "Lists the outcome, failure message, stack trace, frames and duration of every test in the last test/run."
)]
internal sealed class TestResultsQuery(EditorTestModule tests) : EditorQuery<IReadOnlyList<EditorTestResult>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorTestResult> Capture(EditorQueryContext context)
        => tests.results.Skip(context.offset).Take(context.count).ToArray();
}
