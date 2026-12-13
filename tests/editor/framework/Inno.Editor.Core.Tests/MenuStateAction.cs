using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.menu-state", "tests/static-menu")]
[EditorMenu("tests.menu-state", "tests/static-menu", "Tools/State")]
public sealed class MenuStateAction : EditorAction
{
    protected override EditorActionAvailability Query(EditorActionContext context)
        => context.target is MenuStateTarget { enabled: true }
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Current owner is read-only.");

    protected override EditorActionPresentation Describe(EditorActionContext context)
        => context.target is MenuStateTarget target
           ? new EditorActionPresentation(target.visible, target.isChecked, target.label)
           : new EditorActionPresentation(false);

    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context) => new EditorActionResult();
}
