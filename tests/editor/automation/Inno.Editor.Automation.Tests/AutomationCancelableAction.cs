using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-cancelable", description = "Waits for cancellation in the automation transport tests.")]
internal sealed class AutomationCancelableAction : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.Pending(WaitForCancellationAsync(context.cancellationToken));

    private static async Task<EditorActionResult> WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The cancellation barrier unexpectedly completed.");
        }
        catch (OperationCanceledException)
        {
            return EditorActionResult.Failure(EditorActionStatus.Canceled, "The deferred test action was canceled.");
        }
    }
}
