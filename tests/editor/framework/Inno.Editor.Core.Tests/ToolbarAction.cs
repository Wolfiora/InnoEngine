using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.toolbar", "tests/toolbar")]
[EditorToolbarItem("tests.toolbar", "tests/toolbar", EditorToolbarIcon.Play, "Start Runtime", activeIcon: EditorToolbarIcon.Stop)]
public sealed class ToolbarAction : EditorAction
{
    public static bool isChecked;
    public static int executeCount;

    protected override EditorActionState Query(EditorActionContext context)
        => new(true, true, isChecked, isChecked ? "Stop Runtime" : "Start Runtime");

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        executeCount++;
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
