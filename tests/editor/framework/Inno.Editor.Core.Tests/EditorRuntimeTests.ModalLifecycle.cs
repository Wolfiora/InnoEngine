using System;
using Xunit;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void ContentModalDropsQueuedAndStaleActivationsAfterClosing()
    {
        using var modal = new ContentModal();
        EditorContext context = m_runtime.context;
        modal.Open();
        modal.PrepareContent(context);
        EditorPanelContent first = Assert.IsType<EditorPanelContent>(modal.content);
        Action firstClick = ObserveClick(first);
        firstClick();
        modal.PrepareContent(context);
        Assert.Same(first, modal.content);
        Assert.Equal(0, modal.clickCount);
        modal.Draw(context);
        Assert.Equal(1, modal.clickCount);

        firstClick();
        modal.Close();
        modal.Open();
        modal.Draw(context);
        Assert.Equal(1, modal.clickCount);
        EditorPanelContent reopened = Assert.IsType<EditorPanelContent>(modal.content);
        Assert.NotSame(first, reopened);
        firstClick();
        ObserveClick(reopened)();
        modal.Draw(context);
        Assert.Equal(2, modal.clickCount);

        Action reopenedClick = ObserveClick(reopened);
        reopenedClick();
        modal.Dispose();
        reopenedClick();
        modal.Draw(context);
        Assert.Equal(2, modal.clickCount);
        Assert.False(modal.isVisible);
        Assert.Null(modal.content);
        Assert.Throws<ObjectDisposedException>(modal.Open);
    }

    private sealed class ContentModal : EditorContentModal
    {
        internal int clickCount { get; private set; }

        protected override void BuildContent(
            EditorPanelContent content,
            EditorContext context
        ) => content.AddButton("Click", () => clickCount++);
    }
}
