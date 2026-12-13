using System;
using System.Numerics;
using Xunit;
using Inno.Adapter.Presentation;

namespace Inno.Runtime.Tests;

public sealed class PresentationViewportSlotTests
{
    [Fact]
    public void FailedHandoffKeepsTheReadyGenerationAndRejectsRetiredFrames()
    {
        Guid session = Guid.NewGuid();
        var slot = new PresentationViewportSlot(session);
        var first = new PresentationViewportAttachment(session, 1, 5, Vector2.Zero, new Vector2(320, 180), 2, true, true);
        PresentationViewportAttachment next = first with { generation = 2 };
        Assert.True(slot.Present(first, 31, _ => {}));
        Assert.Throws<InvalidOperationException>(() => slot.Present(next, 0, _ => throw new InvalidOperationException()));
        Assert.Equal(first, slot.current);
        Assert.True(slot.Present(next, 0, _ => {}));
        Assert.False(slot.Present(first, 32, _ => Assert.Fail("Retired surface was reattached.")));
        Assert.False(slot.Present(next with { sessionID = Guid.NewGuid() }, 10, _ => Assert.Fail("Wrong session.")));
        Assert.Equal(next, slot.current);
    }

    [Fact]
    public void CoalescesLayoutAndTracksFocusVisibilityAndDockingOnTheSameFrame()
    {
        Guid session = Guid.NewGuid();
        var slot = new PresentationViewportSlot(session);
        var first = new PresentationViewportAttachment(session, 1, 3, Vector2.Zero, new Vector2(800, 600), 1, true, true);
        int installs = 0;
        for (int index = 0; index < 100; index++)
        {
            Assert.True(slot.Present(first, index, _ => installs++));
        }
        Assert.Equal(1, installs);
        PresentationViewportAttachment hidden = first with { visible = false, focused = false };
        Assert.True(slot.Present(hidden, 99, _ => installs++));
        PresentationViewportAttachment docked = first with { viewportID = 7, size = new Vector2(400, 300), scale = 2 };
        Assert.True(slot.Present(docked, 99, _ => installs++));
        Assert.False(slot.Present(first, 98, _ => installs++));
        Assert.Equal(docked, slot.current);
        Assert.Equal(3, installs);
        slot.Hide();
        Assert.Equal(docked with { visible = false, focused = false }, slot.current);
        Assert.False(slot.Present(first, 98, _ => Assert.Fail("Stale frame after detachment.")));
        Assert.True(slot.Present(docked, 99, _ => installs++));
        Assert.Equal(4, installs);
    }
}
