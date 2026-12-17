using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction(ID, description = "Holds the calling client's retirement pending for automation transport tests.")]
internal sealed class AutomationHoldClientRetirementAction(AutomationClientRetirementProbe retirement) : EditorAction
{
    internal const string ID = "tests/automation-hold-client-retirement";

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        retirement.Hold(context.clientID);
        return EditorActionResult.Success();
    }
}
