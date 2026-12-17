using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorPanel("tests.host-service", "Host Service")]
public sealed class HostServicePanel : EditorPanel
{
    public HostServicePanel(
        ITestHostService service,
        EditorRuntimeProbe probe
    ) {
        probe.hostService = service;
    }

    protected override void OnDraw(EditorContext context) => _ = context;
}
