using System;
using System.Numerics;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorViewportInputCaptureTests
{
    [Fact]
    public void TextCaretUsesTheFocusedViewportOriginAndExpiresWithFocus()
    {
        var capture = new EditorViewportInputCapture(_ => 3u);
        var area = new TextInputArea(5f, 7f, 1f, 18f);
        Assert.Null(capture.MapTextInput(area));
        capture.Report(1, new Vector2(100f, 200f), new Vector2(300f), true, true);
        Assert.Equal(new TextInputArea(105f, 207f, 1f, 18f), capture.MapTextInput(area));
        capture.BeginFrame();
        _ = capture.CompleteFrame();
        Assert.Null(capture.MapTextInput(area));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HiddenWindowsAndSuspensionReleaseCompositionWithoutLosingResume(bool consumed)
    {
        var capture = new EditorViewportInputCapture(_ => 1u);
        capture.Report(1, Vector2.Zero, new Vector2(100), true, true);
        Assert.NotNull(capture.Route(new TextCompositionEvent(1, new TextComposition("ni"))));
        var hidden = new WindowVisibilityChangedEvent(1, false);
        if (consumed) hidden.HandleInGlobal();
        Assert.IsType<WindowFocusChangedEvent>(capture.Route(hidden));
        Assert.Equal(0u, capture.focusedWindowID);
        Assert.Null(capture.Route(new TextInputEvent(1, "你")));
        var suspended = new ApplicationSuspensionChangedEvent(true);
        if (consumed) suspended.HandleInGlobal();
        Assert.True(Assert.IsType<ApplicationSuspensionChangedEvent>(capture.Route(suspended)).isSuspended);
        Assert.False(
            Assert.IsType<ApplicationSuspensionChangedEvent>(capture.Route(new ApplicationSuspensionChangedEvent(false))).isSuspended
        );
    }

    [Fact]
    public void TwoViewportsRouteCompositionAndGamepadsOnlyToTheirFocusedOwner()
    {
        var first = new EditorViewportInputCapture(_ => 1u);
        var second = new EditorViewportInputCapture(_ => 1u);
        first.Report(1, Vector2.Zero, new Vector2(100), focused: true, hovered: true);
        second.Report(1, new Vector2(100, 0), new Vector2(100), focused: false, hovered: false);
        Guid controller = Guid.NewGuid();
        var connection = new GamepadEvent(controller, GamepadEventKind.Connected);
        Assert.IsType<GamepadEvent>(first.Route(connection));
        Assert.IsType<GamepadEvent>(second.Route(connection));
        var press = new GamepadEvent(controller, GamepadEventKind.ValueChanged, GamepadControl.South, 1);
        Assert.Same(press, first.Route(press));
        Assert.Null(second.Route(press));
        var composition = new TextCompositionEvent(1, new TextComposition("你"));
        Assert.Same(composition, first.Route(composition));
        Assert.Null(second.Route(composition));
        first.BeginFrame();
        second.BeginFrame();
        first.Report(1, Vector2.Zero, new Vector2(100), focused: false, hovered: false);
        second.Report(1, new Vector2(100, 0), new Vector2(100), focused: true, hovered: true);
        Assert.Equal(1u, first.CompleteFrame());
        Assert.Null(first.Route(press));
        Assert.Same(press, second.Route(press));
        var popupRelease = new GamepadEvent(controller, GamepadEventKind.ValueChanged, GamepadControl.South, 0);
        popupRelease.HandleInGlobal();
        Assert.IsType<WindowFocusChangedEvent>(second.Route(popupRelease));
        Assert.Null(second.Route(composition));
        var disconnect = new GamepadEvent(controller, GamepadEventKind.Disconnected);
        Assert.IsType<GamepadEvent>(first.Route(disconnect));
        Assert.IsType<GamepadEvent>(second.Route(disconnect));
    }
}
