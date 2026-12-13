using System;
using System.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Input.Runtime;

namespace Inno.Input.Tests;

public sealed partial class InputRuntimeTests
{
    [Fact]
    public void RawOnlyScopeReturnsNoActionsAndRejectsMapChanges()
    {
        using IDisposable scope = m_inputExecutionContext.EnterScope(new RawOnlyInput());
        Assert.Same(InputActionFrame.empty, Input.actions);
        Assert.False(Input.SetActionMapEnabled("gameplay", true));
    }

    [Fact]
    public void ActionDeliveryKeepsRawEdgesAndReleasesAConsumedChord()
    {
        var backend = new EventInputBackend(1);
        using var runtime = new InputRuntime(backend, new IdentityAllocator(), new EventDispatcher());
        runtime.SetActionProfile(
            Profile(
                new InputActionDefinition
                {
                    id = "jump",
                    bindings =
                    [
                        new InputActionBinding
                        {
                            id = "keyboard",
                            deviceID = InputActionBinding.KEYBOARD_ID,
                            controlID = nameof(KeyCode.Space),
                            modifiers = KeyModifier.Shift
                        },
                        new InputActionBinding
                        {
                            id = "mouse",
                            deviceID = InputActionBinding.POINTER_ID,
                            controlID = nameof(MouseButton.Left)
                        }
                    ]
                }
            )
        );
        InputDeliveryFrame? observed = null;
        using IDisposable route = runtime.RegisterActionDelivery(frame =>
        {
            observed = frame;
            for (int index = 0; index < frame.raw.changes.Count; index++)
            {
                if (frame.raw.changes[index].kind is InputChangeKind.ButtonPressed or InputChangeKind.KeyReleased)
                {
                    frame.Consume(index);
                }
            }
        });
        runtime.Attach();
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.LeftShift, KeyModifier.Shift));
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.Space, KeyModifier.Shift));
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.Space, KeyModifier.Shift, repeat: true));
        backend.ProcessEvent(new KeyReleasedEvent(1, KeyCode.Space, KeyModifier.Shift));
        backend.ProcessEvent(new MouseButtonPressedEvent(1, MouseButton.Left));

        runtime.BeginFrame(default);
        InputActionFrame previous = Input.actions;
        Assert.True(Input.WasKeyPressed(KeyCode.Space));
        Assert.True(Input.WasKeyReleased(KeyCode.Space));
        Assert.True(Input.WasMouseButtonPressed(MouseButton.Left));
        Assert.Same(Input.snapshot, observed!.raw);
        Assert.Throws<ObjectDisposedException>(() => observed.Consume(0));
        Assert.Equal([new InputActionEdge("jump", true), new InputActionEdge("jump", false)], previous.edges);
        Assert.Equal(new InputActionState(InputActionKind.Button, Vector2.ZERO, true, true), previous.actions["jump"]);
        runtime.EndFrame(default);

        route.Dispose();
        backend.ProcessEvent(new MouseButtonReleasedEvent(1, MouseButton.Left));
        backend.ProcessEvent(new MouseButtonPressedEvent(1, MouseButton.Left));
        runtime.BeginFrame(default);
        Assert.True(Input.actions.actions["jump"].active);
        runtime.EndFrame(default);
        backend.ProcessEvent(new WindowFocusChangedEvent(1, false));

        runtime.BeginFrame(default);
        Assert.True(Input.actions.actions["jump"].released);
        Assert.False(Input.actions.actions["jump"].active);
        Assert.Equal(2, previous.edges.Count);
        runtime.EndFrame(default);
    }

    [Fact]
    public void ActionDeliveryRejectsDuplicateOwnersAndRetiredSessions()
    {
        using var first = new InputRuntime(new EventInputBackend(1), new IdentityAllocator(), new EventDispatcher());
        using var second = new InputRuntime(new EventInputBackend(2), new IdentityAllocator(), new EventDispatcher());
        int firstFrames = 0;
        int secondFrames = 0;
        using IDisposable oldRoute = first.RegisterActionDelivery(_ => firstFrames++);
        Assert.Throws<InvalidOperationException>(() => first.RegisterActionDelivery(_ => {}));
        first.Attach();
        first.BeginFrame(default);
        first.EndFrame(default);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.RegisterActionDelivery(_ => {}));

        using IDisposable currentRoute = second.RegisterActionDelivery(_ => secondFrames++);
        oldRoute.Dispose();
        second.Attach();
        second.BeginFrame(default);
        second.EndFrame(default);
        Assert.Equal(1, firstFrames);
        Assert.Equal(1, secondFrames);
    }

    [Fact]
    public void StandardDevicesShareAnAxisAndReconnectWithAFreshIdentity()
    {
        var backend = new EventInputBackend(1);
        using var runtime = new InputRuntime(backend, new IdentityAllocator(), new EventDispatcher());
        using var other = new InputRuntime(new EventInputBackend(2), new IdentityAllocator(), new EventDispatcher());
        InputActionProfile profile = Profile(new InputActionDefinition
        {
            id = "move",
            kind = InputActionKind.Axis,
            bindings =
            [
                new InputActionBinding
                {
                    id = "keyboard-left",
                    deviceID = InputActionBinding.KEYBOARD_ID,
                    controlID = nameof(KeyCode.A),
                    direction = new Vector2(-1, 0)
                },
                new InputActionBinding
                {
                    id = "stick",
                    deviceID = Gamepad.TYPE_ID,
                    controlID = nameof(GamepadControl.LeftX),
                    deadZone = 0.25f
                }
            ]
        });
        runtime.SetActionProfile(profile);
        other.SetActionProfile(profile);
        runtime.Attach();
        other.Attach();
        Guid gamepad = Guid.NewGuid();
        backend.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        backend.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.LeftX, 0.1));
        runtime.BeginFrame(default);
        RuntimeIdentity old = Assert.Single(Input.snapshot.devices).instance;
        Assert.False(Input.actions.actions["move"].active);
        runtime.EndFrame(default);

        backend.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.LeftX, 0.625));
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.A));
        runtime.BeginFrame(default);
        Assert.Equal(-0.5f, Input.actions.actions["move"].value.x);
        runtime.EndFrame(default);

        other.BeginFrame(default);
        Assert.False(Input.actions.actions["move"].active);
        Assert.Empty(Input.snapshot.devices);
        other.EndFrame(default);

        backend.ProcessEvent(new KeyReleasedEvent(1, KeyCode.A));
        backend.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Disconnected));
        backend.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        runtime.BeginFrame(default);
        Assert.NotEqual(old, Assert.Single(Input.snapshot.devices).instance);
        Assert.True(Input.actions.actions["move"].released);
        Assert.False(Input.actions.actions["move"].active);
        runtime.EndFrame(default);
    }

    [Fact]
    public void SessionProcessorLeaseAndMapPriorityUseTheCurrentProfileCopy()
    {
        using var runtime = new InputRuntime(new EventInputBackend(1), new IdentityAllocator(), new EventDispatcher());
        var binding = new InputActionBinding()
        {
            id = "dial",
            deviceID = "fixture.dial",
            controlID = "position",
            processorID = "fixture.invert",
            processorConfig = "invert"
        };
        var profile = new InputActionProfile()
        {
            maps =
            [
                new InputActionMap
                {
                    id = "game",
                    actions = [new InputActionDefinition { id = "steer", kind = InputActionKind.Axis, bindings = [binding] }]
                },
                new InputActionMap
                {
                    id = "overlay",
                    priority = 5,
                    actions = [
                        new InputActionDefinition { id = "cursor", kind = InputActionKind.Axis, bindings = [binding] }
                    ]
                }
            ]
        };
        runtime.SetActionProfile(profile);
        profile.maps[1].actions[0].id = "uncommitted copy";
        Assert.Throws<InvalidOperationException>(() => runtime.SetActionProfile(new InputActionProfile
        {
            maps = [new InputActionMap(), new InputActionMap()]
        }));
        runtime.Attach();
        using InputDeviceConnection dial = runtime.ConnectDevice("fixture.dial");
        dial.SetValue("position", 0.6);
        using IDisposable processor = runtime.RegisterActionProcessor(
            "fixture.invert",
            (
                value,
                config
            ) => config == "invert" ? -value : value
        );
        runtime.BeginFrame(default);
        Assert.Equal(-0.6f, Input.actions.actions["cursor"].value.x, 5);
        Assert.False(Input.actions.actions["steer"].active);
        Assert.True(Input.SetActionMapEnabled("overlay", false));
        Assert.True(Input.actions.actions["cursor"].active);
        runtime.EndFrame(default);

        runtime.BeginFrame(default);
        Assert.True(Input.actions.actions["cursor"].released);
        Assert.True(Input.actions.actions["steer"].pressed);
        runtime.EndFrame(default);

        processor.Dispose();
        runtime.BeginFrame(default);
        Assert.True(Input.actions.actions["steer"].released);
        Assert.Contains(Input.actions.diagnostics, message => message.Contains("unavailable processor 'fixture.invert'"));
        runtime.EndFrame(default);
    }

    [Fact]
    public void OrthogonalBindingsNormalizeVectorsAndOpposingDirectionsCancel()
    {
        var backend = new EventInputBackend(1);
        using var runtime = new InputRuntime(backend, new IdentityAllocator(), new EventDispatcher());
        runtime.SetActionProfile(
            Profile(new InputActionDefinition
            {
                id = "move",
                kind = InputActionKind.Vector2,
                bindings =
                [
                    new InputActionBinding
                    {
                        id = "left",
                        deviceID = InputActionBinding.KEYBOARD_ID,
                        controlID = nameof(KeyCode.A),
                        direction = new Vector2(-1, 0)
                    },
                    new InputActionBinding
                    {
                        id = "right",
                        deviceID = InputActionBinding.KEYBOARD_ID,
                        controlID = nameof(KeyCode.D)
                    },
                    new InputActionBinding
                    {
                        id = "up",
                        deviceID = InputActionBinding.KEYBOARD_ID,
                        controlID = nameof(KeyCode.W),
                        direction = new Vector2(0, -1)
                    }
                ]
            })
        );
        runtime.Attach();
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.D));
        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.W));
        runtime.BeginFrame(default);
        Vector2 direction = Input.actions.actions["move"].value;
        Assert.Equal(1f, direction.Length(), 5);
        Assert.Equal(direction.x, -direction.y);
        runtime.EndFrame(default);

        backend.ProcessEvent(new KeyPressedEvent(1, KeyCode.A));
        backend.ProcessEvent(new KeyReleasedEvent(1, KeyCode.W));
        runtime.BeginFrame(default);
        Assert.Equal(Vector2.ZERO, Input.actions.actions["move"].value);
        Assert.True(Input.actions.actions["move"].released);
        runtime.EndFrame(default);
    }

    private static InputActionProfile Profile(InputActionDefinition action)
        => new() { maps = [new InputActionMap { id = "game", actions = [action] }] };

    private sealed class RawOnlyInput : IInputService
    {
        public InputSnapshot snapshot => InputSnapshot.empty;
    }
}
