using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.menu-fallback", "tests/shared-menu")]
[EditorMenu("tests.menu-fallback", "tests/shared-menu", "Shared", order: 100)]
public sealed class MenuFallbackAction : EditorAction
{
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
        => isActive ? EditorActionResult.Running() : EditorActionResult.Success();
}
