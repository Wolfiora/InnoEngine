using System;
using Xunit;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void PropertyDrawerUsesSharedHistoryAndRetiresOldControls()
    {
        EditorInteractions interactions = m_runtime.interactions;
        var target = new SelectionQueueTarget();
        Assert.True(m_identities.Register(target));
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        Assert.Null(interactions.OpenPropertyDrawer(reference, "other", "0"));
        EditorPanelContent first = Assert.IsType<EditorPanelContent>(interactions.OpenPropertyDrawer(reference, "value", "0"));
        Action firstClick = ObserveClick(first);
        firstClick();
        Assert.Equal(0, interactions.GetHistory().undoCount);
        Assert.True(interactions.AdvancePropertyDrawer(first));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        firstClick();
        interactions.ClosePropertyDrawer(first);
        firstClick();
        Assert.False(interactions.AdvancePropertyDrawer(first));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        EditorPanelContent second = Assert.IsType<EditorPanelContent>(interactions.OpenPropertyDrawer(reference, "value", "1"));
        Action secondClick = ObserveClick(second);
        secondClick();
        m_types.Rebuild();
        secondClick();
        Assert.False(interactions.AdvancePropertyDrawer(second));
        Assert.Equal(1, interactions.GetHistory().undoCount);

        EditorPanelContent third = Assert.IsType<EditorPanelContent>(interactions.OpenPropertyDrawer(reference, "value", "1"));
        Assert.NotSame(second, third);
        ObserveClick(third)();
        Assert.True(m_identities.Unregister(target));
        Assert.False(interactions.AdvancePropertyDrawer(third));
        Assert.Equal(1, interactions.GetHistory().undoCount);
    }

    [Fact]
    public void FailingDrawerRetiresAllItsOpenControlsAndStopsReopening()
    {
        EditorInteractions interactions = m_runtime.interactions;
        var target = new SelectionQueueTarget();
        Assert.True(m_identities.Register(target));
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        EditorPanelContent open = Assert.IsType<EditorPanelContent>(interactions.OpenPropertyDrawer(reference, "value", "0"));
        Action click = ObserveClick(open);
        click();
        Assert.Null(interactions.OpenPropertyDrawer(reference, "value", "failure"));
        click();
        Assert.False(interactions.AdvancePropertyDrawer(open));
        Assert.Equal(0, interactions.GetHistory().undoCount);
        Assert.Null(interactions.OpenPropertyDrawer(reference, "value", "0"));
    }

    [EditorPropertyDrawer(typeof(SelectionQueueTarget), "value")]
    private sealed class HistoryDrawer(EditorInteractions interactions) : EditorPropertyDrawer
    {
        protected override void BuildContent(
            EditorPanelContent content,
            EditorObjectReference target,
            string valueJson
        ) {
            if (valueJson == "failure")
            {
                throw new InvalidOperationException("Drawer failed while building.");
            }
            content.AddButton("Click", () => interactions.Execute(new EditorActionRequest("tests/owned-history")));
        }
    }
}
