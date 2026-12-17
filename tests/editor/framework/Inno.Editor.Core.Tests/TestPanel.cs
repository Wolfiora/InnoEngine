using System;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorPanel("tests.panel", "Test", defaultOpen: false, menuPath: "Testing")]
public sealed class TestPanel(
    TestModule module,
    EditorRuntimeProbe probe,
    IEditorInteractionHost interactions
) : EditorPanel
{
    private EditorActionClient? m_client;

    public override bool useWindowPadding
        => probe.throwFromWindowPadding ? throw new InvalidOperationException("Injected panel presentation failure.") : true;

    protected override void OnOpen(EditorContext context)
    {
        probe.openCount++;
        m_client = interactions.CreateClient();
        if (probe.throwOnOpen) throw new InvalidOperationException("Injected open failure after acquiring the client.");
    }

    protected override void OnClose(EditorContext context)
    {
        if (probe.pendingCloses-- > 0) throw new RetirementPendingException("Visible panel work has not drained.");
        if (probe.throwOnClose) throw new InvalidOperationException("Injected visible resource retirement failure.");
        m_client?.Dispose();
        m_client = null;
        probe.closeCount++;
        probe.events.Add("panel.close");
    }

    protected override void OnAttach(EditorContext context)
    {
        _ = module;
        if (probe.attachCount == 0)
        {
            probe.firstAttachPrecededModuleStart = probe.startCount == 0;
        }
        probe.attachCount++;
        if (probe.throwOnAttach)
        {
            throw new InvalidOperationException("Injected panel attachment failure.");
        }
    }

    protected override void OnDetach(EditorContext context)
    {
        probe.detachCount++;
        probe.events.Add("panel.detach");
        if (probe.pendingDetaches-- > 0)
        {
            throw new RetirementPendingException("Panel-owned work has not drained.");
        }
        if (probe.throwOnDetach)
        {
            throw new InvalidOperationException("Injected panel detach failure.");
        }
    }

    protected override void OnDraw(EditorContext context) {}
}
