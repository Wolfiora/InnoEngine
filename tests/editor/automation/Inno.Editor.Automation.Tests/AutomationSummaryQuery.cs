using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

/// <summary>
///   Reports the   <see cref="AutomationQuery"/> probe
///   count from compiler <c>XML</c>.
/// </summary>
[EditorQuery("tests.automation-summary-query")]
public sealed class AutomationSummaryQuery : EditorQuery<int>
{
    protected override int Capture(EditorQueryContext context) => 3;
}

/// <summary>
/// This summary must not replace the authored description.
/// </summary>
[EditorQuery("tests.automation-authored-query", description = "Uses the authored description.")]
public sealed class AutomationAuthoredQuery : EditorQuery<int>
{
    protected override int Capture(EditorQueryContext context) => 1;
}

[EditorQuery("tests.automation-undocumented-query")]
public sealed class AutomationUndocumentedQuery : EditorQuery<int>
{
    protected override int Capture(EditorQueryContext context) => 0;
}
