using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorPanel("tests.host-service", "Host Service")]
public sealed class HostServicePanel : EditorPanel
{
    public static ITestHostService? current;

    public HostServicePanel(ITestHostService service)
    {
        current = service;
    }

    protected override void OnDraw(EditorContext context) => _ = context;
}
