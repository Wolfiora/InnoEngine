using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorPanel("tests.automation-panel", "Automation panel", defaultOpen: false)]
public sealed class AutomationPanel : EditorPanel
{
    protected override void OnDraw(EditorContext context) {}
}
