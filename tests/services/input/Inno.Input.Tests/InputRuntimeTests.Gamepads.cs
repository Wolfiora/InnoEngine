using System;
using System.Linq;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Input.Runtime;
using Inno.Runtime.Contracts;
using Inno.Testing.Runtime;

namespace Inno.Input.Tests;

public sealed partial class InputRuntimeTests
{
    [Fact]
    public void PlatformDeviceNotificationsObserveTheCommittedSessionFrame()
    {
        using var source = new EventInputSource(1);
        var events = new EventDispatcher();
        using EventHub hub = events.CreateHub();
        using InputModule runtime = ModuleFixture.Start<InputModule, InputHostModule>(
            new InputRoute(source.CreateBackend),
            new IdentityAllocator(),
            events
        );
        int observed = 0;
        using IDisposable listener = hub.Listen<InputDeviceEvent>(evnt =>
        {
            Assert.Equal(7, Input.snapshot.frameIndex);
            Assert.Contains(Input.snapshot.devices, device => device.instance == evnt.change.instance);
            observed++;
        });
        Guid gamepad = Guid.NewGuid();
        source.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        source.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        var frame = new RuntimeFrame(7, 0.01f, 0.01f, 0.01f, 0.01f, 1, false);
        runtime.BeginFrame(frame);
        Assert.Equal(0, observed);
        events.Flush();
        Assert.Equal(2, observed);
        runtime.EndFrame(frame);
    }

    [Fact]
    public void StandardGamepadsUseSessionDevicesAndRetainSameFrameTransitions()
    {
        using var source = new EventInputSource(1);
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        source.ProcessEvent(new GamepadEvent(first, GamepadEventKind.Connected));
        using InputModule runtime = ModuleFixture.Start<InputModule, InputHostModule>(
            new InputRoute(source.CreateBackend),
            new IdentityAllocator(),
            new EventDispatcher()
        );
        source.ProcessEvent(new GamepadEvent(second, GamepadEventKind.Connected));
        source.ProcessEvent(new GamepadEvent(first, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        source.ProcessEvent(new GamepadEvent(first, GamepadEventKind.ValueChanged, GamepadControl.South, 0));
        source.ProcessEvent(new GamepadEvent(second, GamepadEventKind.ValueChanged, GamepadControl.LeftX, 0.5));
        runtime.BeginFrame(default);
        InputSnapshot old = Input.snapshot;
        runtime.EndFrame(default);
        Assert.Equal(2, old.devices.Count);
        Assert.Equal(Gamepad.TYPE_ID, old.devices[0].typeID);
        Assert.NotEqual(old.devices[0].instance, old.devices[1].instance);
        Assert.Equal(new[] { 1.0, 0.0 }, old.deviceChanges.Where(change => change.controlID == "South").Select(change => change.value));
        Assert.Equal(0.375, m_gamepad.GetValue(old.devices[1], GamepadControl.LeftX, 0.2), precision: 8);
        source.ProcessEvent(new GamepadEvent(first, GamepadEventKind.Disconnected));
        Guid reconnected = Guid.NewGuid();
        source.ProcessEvent(new GamepadEvent(reconnected, GamepadEventKind.Connected));
        runtime.BeginFrame(default);
        InputSnapshot next = Input.snapshot;
        runtime.EndFrame(default);
        Assert.DoesNotContain(next.devices, device => device.instance == old.devices[0].instance);
        Assert.Equal(old.devices[1].instance, next.devices[0].instance);
        Assert.Equal(2, old.devices.Count);
        Assert.Equal(InputDeviceChangeKind.Disconnected, next.deviceChanges[0].kind);
    }

    [Fact]
    public void FocusLossClearsGamepadsAndSourceRetirementDisconnectsThem()
    {
        using var source = new EventInputSource(1);
        using InputModule first = ModuleFixture.Start<InputModule, InputHostModule>(
            new InputRoute(source.CreateBackend),
            new IdentityAllocator(),
            new EventDispatcher()
        );
        using InputModule second = ModuleFixture.Start<InputModule, InputHostModule>(
            new InputRoute(source.CreateBackend),
            new IdentityAllocator(),
            new EventDispatcher()
        );
        Guid connection = Guid.NewGuid();
        source.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.Connected));
        source.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        first.BeginFrame(default);
        InputSnapshot a = Input.snapshot;
        first.EndFrame(default);
        second.BeginFrame(default);
        InputSnapshot b = Input.snapshot;
        second.EndFrame(default);
        Assert.NotEqual(a.devices[0].instance, b.devices[0].instance);
        source.ProcessEvent(new WindowFocusChangedEvent(1, false));
        first.BeginFrame(default);
        InputSnapshot cleared = Input.snapshot;
        first.EndFrame(default);
        Assert.Equal(0, m_gamepad.GetValue(cleared.devices[0], GamepadControl.South));
        Assert.Equal(1, m_gamepad.GetValue(a.devices[0], GamepadControl.South));
        source.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        first.BeginFrame(default);
        Assert.Equal(0, m_gamepad.GetValue(Input.snapshot.devices[0], GamepadControl.South));
        first.EndFrame(default);
        source.ProcessEvent(new WindowFocusChangedEvent(1, true));
        source.ProcessEvent(new GamepadEvent(connection, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        first.BeginFrame(default);
        Assert.Equal(1, m_gamepad.GetValue(Input.snapshot.devices[0], GamepadControl.South));
        first.EndFrame(default);
        source.Dispose();
        first.BeginFrame(default);
        InputSnapshot retired = Input.snapshot;
        first.EndFrame(default);
        Assert.Empty(retired.devices);
        Assert.Equal(InputDeviceChangeKind.Disconnected, Assert.Single(retired.deviceChanges).kind);
    }
}
