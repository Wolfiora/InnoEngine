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
        var output = new PresentationOutputAddress(Guid.NewGuid(), "game-view");
        var slot = new PresentationViewportSlot(output);
        var first = new PresentationViewportAttachment(output, 1, 5, Vector2.Zero, new Vector2(320, 180), 2, true, true);
        PresentationViewportAttachment next = first with { workerGeneration = 2 };
        Assert.True(slot.Present(first, 31, _ => true));
        Assert.False(slot.Present(next, 0, _ => false));
        Assert.Equal(first, slot.current);
        Assert.Throws<InvalidOperationException>(() => slot.Present(next, 0, _ => throw new InvalidOperationException()));
        Assert.Equal(first, slot.current);
        Assert.True(slot.Present(next, 0, _ => true));
        Assert.False(slot.Present(first, 32, _ => throw new InvalidOperationException("Retired surface was reattached.")));
        Assert.False(
            slot.Present(
                next with { output = output with { sessionID = Guid.NewGuid() } },
                10,
                _ => throw new InvalidOperationException("Wrong session.")
            )
        );
        Assert.False(
            slot.Present(
                next with { output = output with { viewportID = "scene-view" } },
                10,
                _ => throw new InvalidOperationException("Wrong output.")
            )
        );
        Assert.Equal(next, slot.current);
    }

    [Fact]
    public void CoalescesLayoutAndTracksFocusVisibilityAndDockingOnTheSameFrame()
    {
        var output = new PresentationOutputAddress(Guid.NewGuid(), "game-view");
        var slot = new PresentationViewportSlot(output);
        var first = new PresentationViewportAttachment(output, 1, 3, Vector2.Zero, new Vector2(800, 600), 1, true, true);
        int installs = 0;
        for (int index = 0; index < 100; index++)
        {
            Assert.True(slot.Present(first, index, Install));
        }
        Assert.Equal(1, installs);
        PresentationViewportAttachment hidden = first with { visible = false, focused = false };
        Assert.True(slot.Present(hidden, 99, Install));
        PresentationViewportAttachment docked = first with { windowID = 7, size = new Vector2(400, 300), scale = 2 };
        Assert.True(slot.Present(docked, 99, Install));
        Assert.False(slot.Present(first, 98, Install));
        Assert.Equal(docked, slot.current);
        Assert.Equal(3, installs);
        slot.Hide();
        Assert.Equal(docked with { visible = false, focused = false }, slot.current);
        Assert.False(slot.Present(first, 98, Install));
        Assert.True(slot.Present(docked, 99, Install));
        Assert.Equal(4, installs);
        Assert.False(slot.Present(docked, 98, Install, requireInstall: true));
        Assert.True(slot.Present(docked, 99, Install, requireInstall: true));
        Assert.True(slot.Present(docked, 100, Install));
        Assert.Equal(5, installs);

        bool Install(PresentationViewportAttachment _)
        {
            installs++;
            return true;
        }
    }
}
