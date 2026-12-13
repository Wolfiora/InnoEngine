using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-deferred", description = "Finishes on a later Editor frame for automation transport tests.")]
public sealed class AutomationDeferredAction : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.Pending(
            Task.Delay(500).ContinueWith(static _ => EditorActionResult.Success(), TaskScheduler.Default)
        );
}
