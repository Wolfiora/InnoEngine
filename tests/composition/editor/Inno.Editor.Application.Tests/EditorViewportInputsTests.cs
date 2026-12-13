using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Editor.PlayMode;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering.Runtime;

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
    public void StablePresentationFocusPreservesVirtualInputUntilARealFocusTransition()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var first = new Endpoint(inputs, "first");
        using var second = new Endpoint(inputs, "second");
        inputs.ReportOutput("first", 1, 200, 300);
        Guid clientID = Guid.NewGuid();

        Focus(inputs, "first");
        Assert.True(inputs.TryAcquireVirtualFocus("first", clientID, 1));
        Assert.True(inputs.Deliver("first", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));

        Focus(inputs, "first");
        Focus(inputs, "first");
        Assert.True(first.Capture().IsKeyDown(KeyCode.A));
        Assert.True(inputs.OwnsVirtualFocus("first", clientID));

        Focus(inputs, "second");
        Assert.False(first.Capture().IsKeyDown(KeyCode.A));
        Assert.False(inputs.OwnsVirtualFocus("first", clientID));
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
    public void AmbiguousFocusAndMissingImagesReleaseEveryHeldControl()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var first = new Endpoint(inputs, "first");
        using var second = new Endpoint(inputs, "second");
        Focus(inputs, "first");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        inputs.BeginFrame();
        inputs.Report("first", 1, Vector2.Zero, new Vector2(100), true, true);
        inputs.Report("second", 1, Vector2.Zero, new Vector2(100), true, true);
        Assert.Throws<InvalidOperationException>(inputs.CompleteFrame);
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.B));
        Assert.False(first.Capture().IsKeyDown(KeyCode.A));
        Assert.False(second.Capture().IsKeyDown(KeyCode.A));
        Focus(inputs, "second");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        inputs.BeginFrame();
        inputs.CompleteFrame();
        Assert.False(second.Capture().IsKeyDown(KeyCode.A));
        Assert.Throws<InvalidOperationException>(() => inputs.Register("first", _ => {}, () => null));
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
        inputs.ReleaseFocus("first");
        Assert.False(inputs.GetOutputInput("first", frame, 200, 300).interactionEnabled);
    }

    [Fact]
    public void AutomationOutputUsesPixelBoundsAndPreservesInjectedPointerAndKeyboard()
    {
        using var inputs = new EditorViewportInputs(static _ => null);
        using var target = new Endpoint(inputs, "preview");
        using var other = new Endpoint(inputs, "other");
        inputs.ReportOutput("preview", 1, 200, 300);
        Assert.False(inputs.GetOutputInput("preview", target.Capture(), 200, 300).interactionEnabled);
        Guid clientID = Guid.NewGuid();
        Assert.True(inputs.TryAcquireVirtualFocus("preview", clientID, 1));

        Assert.True(inputs.Deliver("preview", clientID, 1, new MouseMovedEvent(0, 150, 250)));
        Assert.True(inputs.Deliver("preview", clientID, 1, new MouseButtonPressedEvent(0, MouseButton.Left)));
        Assert.True(inputs.Deliver("preview", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));
        InputSnapshot frame = target.Capture();
        RenderOutputInput output = inputs.GetOutputInput("preview", frame, 200, 300);
        Assert.True(output.interactionEnabled);
        Assert.True(output.pointerInside);
        Assert.Equal(150f, output.pointerPosition.x);
        Assert.Equal(250f, output.pointerPosition.y);
        Assert.True(output.snapshot.WasMouseButtonPressed(MouseButton.Left));
        Assert.True(output.snapshot.WasKeyPressed(KeyCode.A));
        Assert.False(inputs.GetOutputInput("preview", frame, 150, 300).pointerInside);
        Assert.False(inputs.GetOutputInput("other", other.Capture(), 200, 300).interactionEnabled);
        Assert.True(inputs.ReleaseVirtualFocus("preview", clientID));
        inputs.ReleaseFocus("preview");
        Assert.False(inputs.GetOutputInput("preview", target.Capture(), 200, 300).interactionEnabled);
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
        using var fresh = new InputRuntime(
            endpoint.source.CreateBackend(),
            new IdentityAllocator(),
            new EventDispatcher()
        );
        fresh.Attach();
        fresh.BeginFrame(default);
        Assert.Empty(fresh.snapshot.devices);
        fresh.EndFrame(default);
        Assert.True(inputs.TryAcquireVirtualFocus("play", foreign, 1));
        Assert.True(inputs.ReleaseVirtualFocus("play", foreign));
    }

    [Fact]
    public void ReleasingVirtualFocusDoesNotReleasePhysicallyHeldGuiKeysOrControllers()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var endpoint = new Endpoint(inputs, "game-view");
        Guid physicalGamepad = Guid.NewGuid();
        Guid clientID = Guid.NewGuid();
        inputs.ReportOutput("game-view", 1, 200, 300);
        Focus(inputs, "game-view");
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        inputs.ProcessEvent(new MouseMovedEvent(7, 45, 70));
        inputs.ProcessEvent(new MouseButtonPressedEvent(7, MouseButton.Left));
        inputs.ProcessEvent(new GamepadEvent(physicalGamepad, GamepadEventKind.Connected));
        Assert.True(inputs.TryAcquireVirtualFocus("game-view", clientID, 1));
        Assert.False(inputs.Deliver("game-view", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));
        Assert.True(inputs.Deliver("game-view", clientID, 1, new KeyPressedEvent(0, KeyCode.B)));
        Assert.False(
            inputs.Deliver("game-view", clientID, 1, new GamepadEvent(physicalGamepad, GamepadEventKind.Connected))
        );

        Assert.True(inputs.ReleaseVirtualFocus("game-view", clientID));

        InputSnapshot released = endpoint.Capture();
        Assert.True(released.IsKeyDown(KeyCode.A));
        Assert.False(released.WasMouseButtonReleased(MouseButton.Left));
        Assert.False(released.IsKeyDown(KeyCode.B));
        Assert.Equal(physicalGamepad, Assert.Single(endpoint.source.connectedGamepads));
        inputs.ProcessEvent(new KeyReleasedEvent(7, KeyCode.A));
        Assert.False(endpoint.Capture().IsKeyDown(KeyCode.A));
        inputs.ProcessEvent(new MouseButtonReleasedEvent(7, MouseButton.Left));
        Assert.True(endpoint.Capture().WasMouseButtonReleased(MouseButton.Left));

        Assert.True(inputs.TryAcquireVirtualFocus("game-view", clientID, 1));
        Assert.True(inputs.Deliver("game-view", clientID, 1, new KeyPressedEvent(0, KeyCode.C)));
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.C));
        Assert.True(inputs.ReleaseVirtualFocus("game-view", clientID));
        Assert.True(endpoint.Capture().IsKeyDown(KeyCode.C));
        inputs.ProcessEvent(new KeyReleasedEvent(7, KeyCode.C));
        Assert.False(endpoint.Capture().IsKeyDown(KeyCode.C));
    }

    [Fact]
    public void PhysicalKeyUpDoesNotReleaseAStillHeldVirtualKey()
    {
        using var inputs = new EditorViewportInputs(_ => 7);
        using var endpoint = new Endpoint(inputs, "game-view");
        Guid clientID = Guid.NewGuid();
        inputs.ReportOutput("game-view", 1, 200, 300);
        Focus(inputs, "game-view");
        Assert.True(inputs.TryAcquireVirtualFocus("game-view", clientID, 1));
        Assert.True(inputs.Deliver("game-view", clientID, 1, new KeyPressedEvent(0, KeyCode.A)));
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        inputs.ProcessEvent(new KeyReleasedEvent(7, KeyCode.A));

        Assert.True(endpoint.Capture().IsKeyDown(KeyCode.A));
        Assert.True(inputs.ReleaseVirtualFocus("game-view", clientID));
        Assert.False(endpoint.Capture().IsKeyDown(KeyCode.A));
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

    [Fact]
    public void LateInputBackendsInheritFocusAndConnectionTopologyWithoutForeignHeldValues()
    {
        using var original = new EventInputSource(0);
        Guid gamepad = Guid.NewGuid();
        original.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        original.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        IReadOnlyList<Guid> connections = original.connectedGamepads;
        using var inputs = new EditorViewportInputs(_ => 7);
        using var preview = new Endpoint(inputs, "preview", original);
        InputSnapshot before = preview.Capture();
        Assert.Equal(0, m_gamepad.GetValue(Assert.Single(before.devices), GamepadControl.South));
        inputs.ReportOutput("preview", 1, 200, 300);
        Guid clientID = Guid.NewGuid();
        Assert.True(inputs.TryAcquireVirtualFocus("preview", clientID, 1));
        Assert.False(inputs.Deliver("preview", clientID, 1, new GamepadEvent(gamepad, GamepadEventKind.Connected)));
        Assert.Equal(gamepad, Assert.Single(preview.source.connectedGamepads));
        Assert.True(inputs.ReleaseVirtualFocus("preview", clientID));
        preview.source.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        Assert.False(preview.Capture().IsKeyDown(KeyCode.A));
        original.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Disconnected));
        Assert.Equal(gamepad, Assert.Single(connections));
        Assert.Empty(original.connectedGamepads);
    }

    private static void Focus(
        EditorViewportInputs inputs,
        string id
    ) {
        inputs.BeginFrame();
        inputs.Report(id, 1, new Vector2(20, 30), new Vector2(100), true, true);
        inputs.CompleteFrame();
    }

    private sealed class Endpoint : IDisposable
    {
        internal readonly EventInputSource source = new(0, supportsTextInput: true);
        internal readonly IDisposable registration;
        internal readonly InputRuntime runtime;

        internal Endpoint(
            EditorViewportInputs inputs,
            string id,
            IInputEventSource? existing = null
        ) {
            foreach (Guid connection in existing?.connectedGamepads ?? [])
            {
                source.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.Connected));
            }
            this.registration = inputs.Register(
                id,
                source.ProcessEvent,
                () => source.textInputRequest,
                () => source.connectedGamepads
            );
            this.runtime = new InputRuntime(source.CreateBackend(), new IdentityAllocator(), new EventDispatcher());
            runtime.Attach();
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
