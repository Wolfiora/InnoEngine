using Inno.Editor.Core;

namespace Inno.Editor.Automation.Tests;

[EditorPanel("tests.automation-panel", "Automation panel", defaultOpen: false)]
public sealed class AutomationPanel : EditorPanel
{
    protected override void OnDraw(EditorContext context) {}
}
