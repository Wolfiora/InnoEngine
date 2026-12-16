using System;
using Xunit;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Reload;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void ContentPanelDropsQueuedAndStaleActivationsAfterClosing()
    {
        var panel = new ContentPanel();
        EditorContext context = m_runtime.context;
        panel.Attach(context);
        try
        {
            panel.UpdateVisibility(context);
            EditorPanelContent first = Assert.IsType<EditorPanelContent>(panel.content);
            Action firstClick = ObserveClick(first);
            firstClick();
            Assert.Equal(0, panel.clickCount);
            panel.Draw(context);
            Assert.Equal(1, panel.clickCount);

            firstClick();
            panel.SetOpen(false);
            panel.UpdateVisibility(context);
            Assert.Null(panel.content);
            panel.SetOpen(true);
            panel.UpdateVisibility(context);
            EditorPanelContent reopened = Assert.IsType<EditorPanelContent>(panel.content);
            Assert.NotSame(first, reopened);

            firstClick();
            panel.Draw(context);
            Assert.Equal(1, panel.clickCount);
            ObserveClick(reopened)();
            panel.Draw(context);
            Assert.Equal(2, panel.clickCount);
        }
        finally
        {
            panel.Detach(context);
        }
    }

    [Fact]
    public void SelectionBoundPanelRefreshesAndDiscardsItsPreviousCallbacks()
    {
        var first = new SelectionQueueTarget();
        var second = new SelectionQueueTarget();
        Assert.True(m_identities.Register(first));
        Assert.True(m_identities.Register(second));
        m_runtime.interactions.SetSelection(first);

        var panel = new SelectionContentPanel();
        EditorContext context = m_runtime.context;
        panel.Attach(context);
        try
        {
            panel.UpdateVisibility(context);
            EditorPanelContent original = Assert.IsType<EditorPanelContent>(panel.content);
            Action previous = ObserveClick(original, first.identity.persistentID.ToString());
            panel.UpdateVisibility(context);
            Assert.Same(original, panel.content);

            previous();
            m_runtime.interactions.SetSelection(second);
            panel.Draw(context);
            Assert.Null(panel.activatedTarget);

            panel.UpdateVisibility(context);
            EditorPanelContent replacement = Assert.IsType<EditorPanelContent>(panel.content);
            Assert.NotSame(original, replacement);
            previous();
            panel.Draw(context);
            Assert.Null(panel.activatedTarget);

            ObserveClick(replacement, second.identity.persistentID.ToString())();
            panel.Draw(context);
            Assert.Equal(EditorObjectReference.Capture(second), panel.activatedTarget);
        }
        finally
        {
            panel.Detach(context);
        }
    }

    [Fact]
    public void PanelCloseActionRetiresItsClientOutsideActionDispatchAndReopensWithNewResources()
    {
        EditorPanelExtension panel = Assert.Single(m_runtime.panels, value => value.id == "tests.panel");
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).succeeded);
        Assert.Equal(0, TestPanel.openCount);
        Assert.True(panel.Draw(m_runtime.context));
        Assert.Equal(0, TestPanel.openCount);
        m_runtime.Flush();
        Assert.Equal(1, TestPanel.openCount);
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/close-panel", panel.id).succeeded);
        Assert.False(panel.isOpen);
        Assert.True(panel.isClosing);
        Assert.Equal(0, TestPanel.closeCount);
        Assert.True(panel.Draw(m_runtime.context));
        Assert.Equal(0, TestPanel.closeCount);
        m_runtime.Flush();
        Assert.False(panel.isClosing);
        Assert.Equal(1, TestPanel.closeCount);
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).succeeded);
        m_runtime.Update(new EditorFrame());
        Assert.Equal(2, TestPanel.openCount);
        m_runtime.Dispose();
        Assert.Equal(2, TestPanel.closeCount);
    }

    [Fact]
    public void PanelCloseRetainsPendingResourcesAndRejectsReopeningUntilTheyRetire()
    {
        EditorPanelExtension panel = Assert.Single(m_runtime.panels, value => value.id == "tests.panel");
        m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id);
        m_runtime.Update(new EditorFrame());
        TestPanel.pendingCloses = 1;
        m_runtime.interactions.For("editor/global").Execute("editor/close-panel", panel.id);
        m_runtime.Update(new EditorFrame());
        Assert.True(panel.isClosing);
        Assert.Equal(0, TestPanel.closeCount);
        Assert.Equal(
            EditorActionStatus.Unavailable,
            m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).status
        );
        m_runtime.Update(new EditorFrame());
        Assert.False(panel.isClosing);
        Assert.Equal(1, TestPanel.closeCount);
        Assert.True(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).succeeded);
        m_runtime.Update(new EditorFrame());
        Assert.Equal(2, TestPanel.openCount);
    }

    [Fact]
    public void PermanentVisibleResourceRetirementFailureFaultsGenerationAdmission()
    {
        m_runtime.interactions.For("editor/global").Execute("editor/open-panel", "tests.panel");
        m_runtime.Flush();
        TestPanel.throwOnClose = true;
        try
        {
            m_runtime.interactions.For("editor/global").Execute("editor/close-panel", "tests.panel");
            m_runtime.Flush();
            Assert.Equal(GenerationState.Faulted, m_modules.generations.state);
            Assert.Throws<InvalidOperationException>(() => m_modules.generations.EnsureReady("reload after failed close"));
        }
        finally
        {
            TestPanel.throwOnClose = false;
        }
    }

    [Fact]
    public void PendingVisibleResourcesDrainBeforePanelDetachAndModuleShutdown()
    {
        m_runtime.interactions.For("editor/global").Execute("editor/open-panel", "tests.panel");
        m_runtime.Update(new EditorFrame());
        TestPanel.pendingCloses = 2;
        m_runtime.Dispose();
        Assert.Equal(1, TestPanel.closeCount);
        Assert.Equal(1, TestPanel.detachCount);
        Assert.True(ShutdownOrder.events.IndexOf("panel.close") < ShutdownOrder.events.IndexOf("panel.detach"));
        Assert.True(ShutdownOrder.events.IndexOf("panel.detach") < ShutdownOrder.events.IndexOf("module.stop"));
        Assert.True(ADisposeObserverModule.historyAvailableDuringStop);
    }

    [Fact]
    public void FailedPanelOpeningCompensatesAcquiredResourcesWithoutDrawing()
    {
        EditorPanelExtension panel = Assert.Single(m_runtime.panels, value => value.id == "tests.panel");
        TestPanel.throwOnOpen = true;
        m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id);
        m_runtime.Update(new EditorFrame());
        Assert.False(panel.isOpen);
        Assert.True(panel.isClosing);
        m_runtime.Update(new EditorFrame());
        Assert.False(panel.isClosing);
        Assert.Equal(1, TestPanel.closeCount);
        Assert.False(m_runtime.interactions.For("editor/global").Execute("editor/open-panel", panel.id).succeeded);
    }

    private static Action ObserveClick(
        EditorPanelContent content,
        string expectedLabel = "Panel"
    ) {
        Action? click = null;
        content.Present(
            text => Assert.Equal(expectedLabel, text),
            (
                label,
                activate
            ) =>
            {
                Assert.Equal("Click", label);
                click = activate;
            }
        );
        return Assert.IsAssignableFrom<Action>(click);
    }

    private sealed class ContentPanel : EditorContentPanel
    {
        internal int clickCount { get; private set; }

        protected override void BuildContent(EditorContext context)
        {
            ui.AddLabel("Panel");
            ui.AddButton("Click", () => clickCount++);
        }
    }

    private sealed class SelectionContentPanel : EditorContentPanel
    {
        public EditorObjectReference? activatedTarget { get; private set; }

        protected override bool refreshOnSelectionChange => true;

        protected override void BuildContent(EditorContext context)
        {
            EditorObjectReference? target = context.queries.GetSelection().primaryReference;
            ui.AddLabel(target?.persistentID.ToString() ?? "No selection");
            ui.AddButton("Click", () => activatedTarget = target);
        }
    }
}
