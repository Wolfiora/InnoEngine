using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

#pragma warning disable CS1591 // The fixture proves that an undocumented query reports an empty description.
[EditorQuery("tests.automation-undocumented-query")]
public sealed class AutomationUndocumentedQuery : EditorQuery<int>
{
    protected override int Capture(EditorQueryContext context) => 0;
}
#pragma warning restore CS1591
