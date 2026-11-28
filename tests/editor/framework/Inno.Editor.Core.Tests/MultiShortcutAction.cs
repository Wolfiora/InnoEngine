using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.multiple-shortcuts", "tests/multiple-shortcuts")]
[EditorShortcut("tests.multiple-shortcuts", "tests/multiple-shortcuts", KeyCode.F3)]
[EditorShortcut("tests.multiple-shortcuts", "tests/multiple-shortcuts", KeyCode.F4)]
public sealed class MultiShortcutAction : EditorAction
{
    public static int executeCount;

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        executeCount++;
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
