using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

/// <summary>
/// Reports the <see cref="AutomationQuery"/> probe
/// count from compiler <c>XML</c>.
/// </summary>
[EditorQuery("tests.automation-summary-query")]
public sealed class AutomationSummaryQuery : EditorQuery<int>
{
    /// <inheritdoc/>
    protected override int Capture(EditorQueryContext context) => 3;
}
