using System;
using System.Numerics;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Input;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorViewportInputCaptureTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DispatcherRoutesInputOnlyAfterEditorConsumption(bool globalConsumption)
    {
        var dispatcher = new EventDispatcher();
        using EventHub ui = dispatcher.CreateHub(100);
        using IDisposable subscription = ui.Listen<KeyPressedEvent>(evnt =>
        {
            if (globalConsumption)
            {
                evnt.HandleInGlobal();
            }
            else
            {
                evnt.HandleInHub();
            }
        });
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        Event? routed = null;
        dispatcher.dispatched += evnt => routed = capture.Route(evnt);
        var pressed = new KeyPressedEvent(42, KeyCode.A);
        dispatcher.Enqueue(pressed);

        Assert.Null(routed);
        dispatcher.Flush();

        if (globalConsumption)
        {
            Assert.Null(routed);
        }
        else
        {
            Assert.Same(pressed, routed);
        }
    }

    [Fact]
    public void ConsumedEventsCannotStartCapture()
    {
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        var pressed = new MouseButtonPressedEvent(42, MouseButton.Left);
        var moved = new MouseMovedEvent(42, 10f, 10f);
        pressed.HandleInGlobal();
        moved.HandleInGlobal();

        Assert.Null(capture.Route(pressed));
        Assert.Null(capture.Route(moved));
        Assert.Null(capture.Route(new MouseMovedEvent(42, 150f, 150f)));
        Assert.Null(capture.Route(new MouseButtonReleasedEvent(42, MouseButton.Left)));
    }

    [Theory]
    [InlineData("key")]
    [InlineData("button")]
    [InlineData("focus")]
    [InlineData("close")]
    public void ConsumedReleasesResetHeldInputWithoutReplayingTheEvent(string releaseKind)
    {
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        Assert.NotNull(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
        Assert.NotNull(capture.Route(new MouseButtonPressedEvent(42, MouseButton.Left)));
        Event release = releaseKind switch
        {
            "key" => new KeyReleasedEvent(42, KeyCode.A),
            "button" => new MouseButtonReleasedEvent(42, MouseButton.Left),
            "focus" => new WindowFocusChangedEvent(42, false),
            "close" => new WindowCloseEvent(42),
            _ => throw new ArgumentException("Unknown release kind.", nameof(releaseKind))
        };
        release.HandleInGlobal();

        WindowFocusChangedEvent reset = Assert.IsType<WindowFocusChangedEvent>(capture.Route(release));
        Assert.False(reset.isFocused);
        Assert.Equal(42u, reset.windowID);
        Assert.False(reset.isGlobalHandled);
        Assert.Null(capture.Route(release));
        Assert.Null(capture.Route(new KeyPressedEvent(42, KeyCode.B)));
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        Assert.Equal(0u, capture.CompleteFrame());
        Assert.Equal(0u, capture.CompleteFrame());

        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        Assert.Null(capture.Route(new MouseMovedEvent(42, 150f, 150f)));
        Assert.Null(capture.Route(new MouseButtonReleasedEvent(42, MouseButton.Left)));
        Assert.NotNull(capture.Route(new KeyPressedEvent(42, KeyCode.B)));
    }

    [Fact]
    public void DetachedFocusedGameViewReceivesOnlyItsWindowInput()
    {
        var capture = new EditorViewportInputCapture(id => id == 9 ? 42u : null);
        capture.BeginFrame();
        capture.Report(9, new Vector2(20f, 30f), new Vector2(100f, 80f), focused: true, hovered: true);
        Assert.Equal(0u, capture.CompleteFrame());

        Assert.Null(capture.Route(new KeyPressedEvent(1, KeyCode.A)));
        Assert.IsType<KeyPressedEvent>(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
        MouseMovedEvent moved = Assert.IsType<MouseMovedEvent>(capture.Route(new MouseMovedEvent(42, 25f, 35f)));
        Assert.Equal(5f, moved.x);
        Assert.Equal(5f, moved.y);
        Assert.IsType<MouseButtonPressedEvent>(capture.Route(new MouseButtonPressedEvent(42, MouseButton.Left)));
        Assert.Null(capture.Route(new MouseButtonPressedEvent(1, MouseButton.Right)));
    }

    [Fact]
    public void OccludedOrUnfocusedGameViewCannotStartPointerInput()
    {
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: false);
        capture.CompleteFrame();

        Assert.Null(capture.Route(new MouseMovedEvent(42, 30f, 30f)));
        Assert.Null(capture.Route(new MouseButtonPressedEvent(42, MouseButton.Left)));

        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: false, hovered: true);
        capture.CompleteFrame();
        Assert.Null(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
    }

    [Fact]
    public void FocusLossAndHiddenPanelReleaseHeldInput()
    {
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        capture.CompleteFrame();
        Assert.IsType<KeyPressedEvent>(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
        Assert.IsType<MouseButtonPressedEvent>(capture.Route(new MouseButtonPressedEvent(42, MouseButton.Left)));

        capture.BeginFrame();
        Assert.Equal(42u, capture.CompleteFrame());
        Assert.Null(capture.Route(new MouseButtonReleasedEvent(42, MouseButton.Left)));

        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        capture.CompleteFrame();
        Assert.IsType<KeyPressedEvent>(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
        Assert.IsType<WindowFocusChangedEvent>(capture.Route(new WindowFocusChangedEvent(42, false)));
        Assert.Null(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
        Assert.Equal(0u, capture.CompleteFrame());
    }

    [Fact]
    public void CapturedPointerCanReleaseOutsideImage()
    {
        var capture = new EditorViewportInputCapture(_ => 42u);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        capture.CompleteFrame();

        Assert.IsType<MouseButtonPressedEvent>(capture.Route(new MouseButtonPressedEvent(42, MouseButton.Left)));
        Assert.IsType<MouseMovedEvent>(capture.Route(new MouseMovedEvent(42, 150f, 150f)));
        Assert.IsType<MouseButtonReleasedEvent>(capture.Route(new MouseButtonReleasedEvent(42, MouseButton.Left)));
        Assert.Null(capture.Route(new MouseButtonReleasedEvent(42, MouseButton.Left)));
    }

    [Fact]
    public void MovingGameViewToAnotherPlatformWindowResetsOldInput()
    {
        uint currentWindowID = 1;
        var capture = new EditorViewportInputCapture(_ => currentWindowID);
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        capture.CompleteFrame();
        Assert.IsType<KeyPressedEvent>(capture.Route(new KeyPressedEvent(1, KeyCode.A)));

        currentWindowID = 42;
        capture.BeginFrame();
        capture.Report(9, Vector2.Zero, new Vector2(100f), focused: true, hovered: true);
        Assert.Equal(1u, capture.CompleteFrame());
        Assert.Null(capture.Route(new KeyPressedEvent(1, KeyCode.A)));
        Assert.IsType<KeyPressedEvent>(capture.Route(new KeyPressedEvent(42, KeyCode.A)));
    }
}
