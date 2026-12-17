using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.toolbar", "tests/toolbar")]
[EditorToolbarItem("tests.toolbar", "tests/toolbar", EditorToolbarIcon.Play, "Start Runtime", activeIcon: EditorToolbarIcon.Stop)]
public sealed class ToolbarAction(EditorActionProbe probe) : EditorAction
{
    protected override EditorActionPresentation Describe(EditorActionContext context)
        => new(true, probe.isChecked, probe.isChecked ? "Stop Runtime" : "Start Runtime");

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        probe.toolbarCount++;
        return EditorActionResult.Success();
    }
}
