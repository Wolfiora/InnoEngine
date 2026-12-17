using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests/owned-history", transactional = true)]
public sealed class OwnedHistoryAction(EditorActionProbe probe) : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        EditorHistoryResult result = context.history.Execute(
            "Change neutral value",
            NeutralHistoryHandler.CreateChange(probe.historyValue, probe.historyValue + 1)
        );
        return EditorActionResult.FromHistory(result);
    }
}
