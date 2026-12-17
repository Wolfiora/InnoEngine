using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-deferred-completion", description = "Completes on the test owner thread.")]
internal sealed class AutomationDeferredCompletionAction(AutomationDeferredCompletion completion) : EditorAction
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext context) => EditorActionResult.Pending(completion.task);
}
