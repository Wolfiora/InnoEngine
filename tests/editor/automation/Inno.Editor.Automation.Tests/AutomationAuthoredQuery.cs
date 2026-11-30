using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

/// <summary>
/// This summary must not replace the authored description.
/// </summary>
[EditorQuery("tests.automation-authored-query", description = "Uses the authored description.")]
public sealed class AutomationAuthoredQuery : EditorQuery<int>
{
    /// <inheritdoc/>
    protected override int Capture(EditorQueryContext context) => 1;
}
