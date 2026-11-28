using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.menu")]
public sealed class MenuAction : EditorAction
{
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
        => isActive ? EditorActionResult.Running() : EditorActionResult.Success();
}
