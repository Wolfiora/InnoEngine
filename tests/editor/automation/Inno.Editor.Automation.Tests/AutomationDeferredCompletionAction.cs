using System;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

/// <summary>
/// Supplies a deferred action result to automation dispatcher tests.
/// </summary>
[EditorAction("tests/automation-deferred-completion", description = "Completes on the test owner thread.")]
public sealed class AutomationDeferredCompletionAction : EditorAction
{
    private static TaskCompletionSource<EditorActionResult>? s_completion;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        _ = context;
        return EditorActionResult.Pending(
            s_completion?.Task ?? throw new System.InvalidOperationException("The deferred completion was not started.")
        );
    }

    internal static void Begin()
        => s_completion = new TaskCompletionSource<EditorActionResult>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

    internal static void Complete(EditorActionResult result)
    {
        if (s_completion is null || !s_completion.TrySetResult(result))
        {
            throw new System.InvalidOperationException("The deferred completion was not pending.");
        }
    }

    internal static void Fail(Exception failure)
    {
        if (s_completion is null || !s_completion.TrySetException(failure))
        {
            throw new InvalidOperationException("The deferred completion was not pending.");
        }
    }
}
