using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering.Runtime;
using Inno.Testing.Runtime;

namespace Inno.Editor.Application.Tests;

public sealed class EditorViewportInputsTests
{
    private readonly Gamepad m_gamepad = new();

    [Fact]
    public void RegistrationReservesTheRouteUntilInitializationSucceedsOrRollsBack()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        Guid gamepad = Guid.NewGuid();
        Guid client = Guid.NewGuid();
        void Reject(Event evnt)
        {
            Assert.False(inputs.Contains("preview"));
            Assert.Throws<InvalidOperationException>(() => inputs.Register("preview", _ => {}, () => null));
            throw new FormatException("Input source rejected initialization.");
        }

        Assert.Throws<FormatException>(() => inputs.Register("preview", Reject, () => null, () => [gamepad]));
        using IDisposable current = inputs.Register("preview", _ => {}, () => null);
        Assert.Throws<InvalidOperationException>(() => inputs.Register("preview", _ => {}, () => null));
        inputs.ReportOutput("preview", 1, 20, 20);
        Assert.True(inputs.TryAcquireVirtualFocus("preview", client, 1));
        Assert.True(inputs.Deliver("preview", client, 1, new GamepadEvent(gamepad, GamepadEventKind.Connected)));

        current.Dispose();
        Assert.False(inputs.TryAcquireVirtualFocus("preview", client, 1));
        using IDisposable replacement = inputs.Register("preview", _ => {}, () => null);
        inputs.ReportOutput("preview", 2, 20, 20);
        current.Dispose();
        Assert.False(inputs.TryAcquireVirtualFocus("preview", client, 1));
        Assert.True(inputs.TryAcquireVirtualFocus("preview", client, 2));
    }

    [Fact]
    public void OwnerShutdownRevokesAllRoutesEvenIfOneReleaseFails()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        Guid client = Guid.NewGuid();
        List<Event> events = [];
        using IDisposable first = inputs.Register("first", evnt =>
        {
            if (evnt is KeyReleasedEvent) throw new InvalidOperationException("Release failed.");
        }, () => null);
        using IDisposable second = inputs.Register("second", events.Add, () => null);
        foreach (string id in new[] { "first", "second" })
        {
            inputs.ReportOutput(id, 1, 20, 20);
            Assert.True(inputs.TryAcquireVirtualFocus(id, client, 1));
            Assert.True(inputs.Deliver(id, client, 1, new KeyPressedEvent(0, KeyCode.A)));
        }

        AggregateException failure = Assert.Throws<AggregateException>(inputs.Dispose);
        first.Dispose();
        second.Dispose();

        Assert.Equal("Release failed.", Assert.Single(failure.InnerExceptions).Message);
        Assert.Single(events.OfType<KeyReleasedEvent>());
        Assert.Throws<ObjectDisposedException>(() => inputs.Contains("second"));
        Assert.Throws<ObjectDisposedException>(() => inputs.Register("first", _ => {}, () => null));
    }

    [Fact]
    public void PhysicalGamepadCaptureAdmitsOneControlAndRestoresNormalRouting()
    {
        var controls = new Gamepad();
        using var inputs = new EditorViewportInputs(_ => 7);
        using var endpoint = new Endpoint(inputs, "game");
        Focus(inputs, "game");
        Guid gamepad = Guid.NewGuid();
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        List<GamepadControl> captures = [];
        using IDisposable capture = inputs.CaptureNextGamepadControl(captures.Add);
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.LeftX, 0.3));
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.East, 1));
        Assert.Equal([GamepadControl.South], captures);
        InputDeviceState device = Assert.Single(endpoint.Capture().devices);
        Assert.Equal(0, controls.GetValue(device, GamepadControl.South));
        Assert.Equal(1, controls.GetValue(device, GamepadControl.East));

        inputs.CaptureNextGamepadControl(captures.Add).Dispose();
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        Assert.Equal([GamepadControl.South], captures);
        Assert.Equal(1, controls.GetValue(Assert.Single(endpoint.Capture().devices), GamepadControl.South));
    }

    [Fact]
    public void FocusTransfersOrderedInputAndReleasesThePreviousSession()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var first = new Endpoint(inputs, "first");
        using var second = new Endpoint(inputs, "second");
        Guid gamepad = Guid.NewGuid();
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        Focus(inputs, "first");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        inputs.ProcessEvent(new TextCompositionEvent(7, new TextComposition("ni")));
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        InputSnapshot original = first.Capture();
        InputSnapshot inactive = second.Capture();
        Assert.True(original.IsKeyDown(KeyCode.A));
        Assert.NotNull(original.composition);
        Assert.Equal(1, m_gamepad.GetValue(Assert.Single(original.devices), GamepadControl.South));
        Assert.False(inactive.IsKeyDown(KeyCode.A));
        Assert.Null(inactive.composition);
        Assert.Equal(0, m_gamepad.GetValue(Assert.Single(inactive.devices), GamepadControl.South));
        using var late = new Endpoint(inputs, "late");
        Assert.Equal(0, m_gamepad.GetValue(Assert.Single(late.Capture().devices), GamepadControl.South));

        Focus(inputs, "second");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.B));
        inputs.ProcessEvent(new KeyReleasedEvent(7, KeyCode.B));
        inputs.ProcessEvent(new TextInputEvent(7, "你"));
        InputSnapshot released = first.Capture();
        InputSnapshot selected = second.Capture();
        Assert.False(released.IsKeyDown(KeyCode.A));
        Assert.Null(released.composition);
        Assert.Equal(0, m_gamepad.GetValue(Assert.Single(released.devices), GamepadControl.South));
        Assert.True(selected.WasKeyPressed(KeyCode.B));
        Assert.True(selected.WasKeyReleased(KeyCode.B));
        Assert.Equal("你", Assert.Single(selected.textInput));
        Assert.True(original.IsKeyDown(KeyCode.A));
        Assert.NotNull(original.composition);
        inputs.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Disconnected));
        Assert.Empty(first.Capture().devices);
        Assert.Empty(second.Capture().devices);
        Assert.Empty(late.Capture().devices);
    }

    [Fact]
    public void AutomationInputFocusesOnlyItsSessionUntilPresentationFocusMoves()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var first = new Endpoint(inputs, "first");
        using var second = new Endpoint(inputs, "second");
        inputs.ReportOutput("first", 1, 200, 300);
        inputs.ReportOutput("second", 1, 200, 300);
        Guid clientID = Guid.NewGuid();
        Assert.False(inputs.Deliver("missing", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(inputs.TryAcquireVirtualFocus("first", clientID, 1));
        Assert.True(inputs.Deliver("first", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(first.Capture().IsKeyDown(KeyCode.A));
        Assert.False(second.Capture().IsKeyDown(KeyCode.A));
        Focus(inputs, "second");
        Assert.False(first.Capture().IsKeyDown(KeyCode.A));
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.B));
        Assert.True(second.Capture().IsKeyDown(KeyCode.B));
        Assert.False(first.Capture().IsKeyDown(KeyCode.B));
    }

    [Fact]
    public void ClosingTheFocusedImageCancelsTextAndDoesNotAffectAnotherPreview()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var first = new Endpoint(inputs, "first");
        using var second = new Endpoint(inputs, "second");
        Focus(inputs, "first");
        using TextInputSession text = first.runtime.BeginTextInput(new TextInputArea(3f, 4f, 1f, 12f));
        Assert.True(inputs.TryGetTextInput(out uint window, out TextInputRequest? request));
        Assert.Equal(7u, window);
        Assert.Equal(new TextInputArea(23f, 34f, 1f, 12f), request!.area);
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        first.registration.Dispose();
        Assert.False(inputs.TryGetTextInput(out _, out _));
        Assert.False(first.Capture().IsKeyDown(KeyCode.A));
        Assert.False(inputs.Contains("first"));
        Assert.True(inputs.Contains("second"));
        Focus(inputs, "second");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.B));
        Assert.True(second.Capture().IsKeyDown(KeyCode.B));
        Assert.False(first.Capture().IsKeyDown(KeyCode.B));
    }

    [Fact]
    public void OutputCoordinatesUseTheSessionFrameAndCurrentViewportScale()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var endpoint = new Endpoint(inputs, "first");
        Focus(inputs, "first");
        inputs.ProcessEvent(new MouseMovedEvent(7, 45, 70));
        InputSnapshot frame = endpoint.Capture();
        RenderOutputInput output = inputs.GetOutputInput("first", frame, 200, 300);
        Assert.Same(frame, output.snapshot);
        Assert.Equal(50f, output.pointerPosition.x);
        Assert.Equal(120f, output.pointerPosition.y);
        Assert.True(output.pointerInside);
        inputs.ReportOutput("first", 1, 200, 300);
        inputs.ProcessEvent(new MouseMovedEvent(7, 45, 70));
        inputs.ProcessEvent(new MouseButtonPressedEvent(7, MouseButton.Left));
        frame = endpoint.Capture();
        Assert.True(frame.WasMouseButtonPressed(MouseButton.Left));
        Assert.Equal(output.pointerPosition, frame.mousePosition);
        Assert.Equal(frame.mousePosition, inputs.GetOutputInput("first", frame, 200, 300).pointerPosition);
        inputs.ReleaseFocus("first");
        Assert.False(inputs.GetOutputInput("first", frame, 200, 300).interactionEnabled);
    }

    [Fact]
    public void VirtualFocusIsClientScopedAndRetirementClearsPressedInputAndCachedControllers()
    {
        using var inputs = new EditorViewportInputs(static _ => null);
        using var endpoint = new Endpoint(inputs, "play");
        Guid owner = Guid.NewGuid();
        Guid foreign = Guid.NewGuid();
        Guid gamepad = Guid.NewGuid();
        inputs.ReportOutput("play", 1, 200, 300);
        Assert.False(inputs.Deliver("play", owner, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(inputs.TryAcquireVirtualFocus("play", owner, 1));
        Assert.False(inputs.TryAcquireVirtualFocus("play", foreign, 1));
        Assert.False(inputs.ReleaseVirtualFocus("play", foreign));
        Assert.False(inputs.Deliver("play", foreign, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(inputs.Deliver("play", owner, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(inputs.Deliver("play", owner, 1, new MouseButtonPressedEvent(0, MouseButton.Right)));
        Assert.True(inputs.Deliver("play", owner, 1, new GamepadEvent(gamepad, GamepadEventKind.Connected)));
        Assert.True(
            inputs.Deliver(
                "play",
                owner,
                1,
                new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1)
            )
        );
        Assert.Equal(gamepad, Assert.Single(endpoint.source.connectedGamepads));

        inputs.ReleaseClientVirtualFocus(owner);

        Assert.False(inputs.OwnsVirtualFocus("play", owner));
        InputSnapshot released = endpoint.Capture();
        Assert.False(released.IsKeyDown(KeyCode.A));
        Assert.True(released.WasMouseButtonReleased(MouseButton.Right));
        Assert.Empty(endpoint.source.connectedGamepads);
        using InputModule fresh = StartInput(endpoint.source);
        fresh.BeginFrame(default);
        Assert.Empty(fresh.snapshot.devices);
        fresh.EndFrame(default);
        Assert.True(inputs.TryAcquireVirtualFocus("play", foreign, 1));
        Assert.True(inputs.ReleaseVirtualFocus("play", foreign));
    }

    [Fact]
    public void NativeWindowFocusLossReleasesVirtualInput()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var endpoint = new Endpoint(inputs, "game-view");
        Guid clientID = Guid.NewGuid();
        inputs.ReportOutput("game-view", 1, 200, 300);
        Focus(inputs, "game-view");
        Assert.True(inputs.TryAcquireVirtualFocus("game-view", clientID, 1));
        Assert.True(inputs.Deliver("game-view", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));

        inputs.ProcessEvent(new WindowFocusChangedEvent(7, false));

        Assert.False(inputs.OwnsVirtualFocus("game-view", clientID));
        Assert.False(endpoint.Capture().IsKeyDown(KeyCode.A));
    }

    private static void Focus(
        EditorViewportInputs inputs,
        string id
    ) {
        inputs.BeginFrame();
        inputs.Report(id, 1, new Vector2(20, 30), new Vector2(100), true, true);
        inputs.CompleteFrame();
    }

    private static InputModule StartInput(IInputEventSource source)
        => ModuleFixture.Start<InputModule>(new InputBackend(source.CreateBackend));

    private sealed class Endpoint : IDisposable
    {
        internal readonly EventInputSource source = new(0, supportsTextInput: true);
        internal readonly IDisposable registration;
        internal readonly InputModule runtime;

        internal Endpoint(
            EditorViewportInputs inputs,
            string id
        ) {
            this.registration = inputs.Register(
                id,
                source.ProcessEvent,
                () => source.textInputRequest,
                () => source.connectedGamepads
            );
            this.runtime = StartInput(source);
        }

        public void Dispose()
        {
            registration.Dispose();
            runtime.Dispose();
            source.Dispose();
        }

        internal InputSnapshot Capture()
        {
            runtime.BeginFrame(default);
            InputSnapshot frame = runtime.snapshot;
            runtime.EndFrame(default);
            return frame;
        }
    }
}
