using System;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorPanel("tests.panel", "Test", defaultOpen: false, menuPath: "Testing")]
public sealed class TestPanel(
    TestModule module,
    IEditorInteractionHost interactions
) : EditorPanel
{
    public static int openCount;
    public static int closeCount;
    public static int pendingCloses;
    public static bool throwOnOpen;
    public static bool throwOnClose;
    public static int attachCount;
    public static int detachCount;
    public static bool firstAttachPrecededModuleStart;
    public static bool throwFromWindowPadding;
    public static bool throwOnAttach;
    public static bool throwOnDetach;
    public static int pendingDetaches;

    private EditorActionClient? m_client;

    public override bool useWindowPadding
        => throwFromWindowPadding ? throw new InvalidOperationException("Injected panel presentation failure.") : true;

    protected override void OnOpen(EditorContext context)
    {
        openCount++;
        m_client = interactions.CreateClient();
        if (throwOnOpen) throw new InvalidOperationException("Injected open failure after acquiring the client.");
    }

    protected override void OnClose(EditorContext context)
    {
        if (pendingCloses-- > 0) throw new RetirementPendingException("Visible panel work has not drained.");
        if (throwOnClose) throw new InvalidOperationException("Injected visible resource retirement failure.");
        m_client?.Dispose();
        m_client = null;
        closeCount++;
        ShutdownOrder.events.Add("panel.close");
    }

    protected override void OnAttach(EditorContext context)
    {
        _ = module;
        if (attachCount == 0)
        {
            firstAttachPrecededModuleStart = TestModule.startCount == 0;
        }
        attachCount++;
        if (throwOnAttach)
        {
            throw new InvalidOperationException("Injected panel attachment failure.");
        }
    }

    protected override void OnDetach(EditorContext context)
    {
        detachCount++;
        ShutdownOrder.events.Add("panel.detach");
        if (pendingDetaches-- > 0)
        {
            throw new RetirementPendingException("Panel-owned work has not drained.");
        }
        if (throwOnDetach)
        {
            throw new InvalidOperationException("Injected panel detach failure.");
        }
    }

    protected override void OnDraw(EditorContext context) {}
}
