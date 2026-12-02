using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction(C_ID, description = "Holds the calling client's retirement pending for automation transport tests.")]
public sealed class AutomationHoldClientRetirementAction : EditorAction
{
    internal const string C_ID = "tests/automation-hold-client-retirement";

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        AutomationClientRetirementProbe.Hold(context.clientID);
        return EditorActionResult.Success();
    }
}
