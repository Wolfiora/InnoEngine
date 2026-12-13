using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Native.Sdl3;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class GamepadTests
{
    [Fact]
    public void VirtualConnectionsOwnIndependentNativeHandlesAndOrderedValues()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(GamepadTests) + "." + nameof(VirtualConnectionsOwnIndependentNativeHandlesAndOrderedValues)
        )) {
            return;
        }
        using var module = new Sdl3NativeModule();
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        SDLVirtualJoystickDesc descriptor = default;
        descriptor.Version = (uint)sizeof(SDLVirtualJoystickDesc);
        descriptor.Type = (ushort)SDLJoystickType.SDL_JOYSTICK_TYPE_GAMEPAD;
        descriptor.Naxes = 6;
        descriptor.Nbuttons = 15;
        descriptor.AxisMask = 0x3F;
        descriptor.ButtonMask = 0x7FFF;
        uint first = module.context.Raw.AttachVirtualJoystick(&descriptor);
        uint second = module.context.Raw.AttachVirtualJoystick(&descriptor);
        Assert.NotEqual(0u, first);
        Assert.NotEqual(0u, second);
        try
        {
            GamepadEvent[] connected = Drain(app).Where(evnt => evnt.kind == GamepadEventKind.Connected).ToArray();
            Assert.Equal(2, connected.Length);
            Assert.NotEqual(connected[0].connection, connected[1].connection);
            SDLEvent native = default;
            native.Gbutton.Type = SDLEventType.GamepadButtonDown;
            native.Gbutton.Which = first;
            native.Gbutton.Button = (byte)SDLGamepadButton.SDL_GAMEPAD_BUTTON_SOUTH;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&native));
            native.Gbutton.Type = SDLEventType.GamepadButtonUp;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&native));
            native = default;
            native.Gaxis.Type = SDLEventType.GamepadAxisMotion;
            native.Gaxis.Which = second;
            native.Gaxis.Axis = (byte)SDLGamepadAxis.SDL_GAMEPAD_AXIS_LEFTX;
            native.Gaxis.Value = short.MinValue;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&native));
            GamepadEvent[] changes = Drain(app).Where(evnt => evnt.kind == GamepadEventKind.ValueChanged).ToArray();
            Assert.Equal(new[] { 1.0, 0.0 }, changes.Where(evnt => evnt.control == GamepadControl.South).Select(evnt => evnt.value));
            GamepadEvent axis = Assert.Single(changes.Where(evnt => evnt.control == GamepadControl.LeftX));
            Assert.Equal(-1, axis.value);
            Assert.NotEqual(changes[0].connection, axis.connection);
            Assert.True(module.context.DetachVirtualJoystick(first));
            first = 0;
            GamepadEvent removed = Assert.Single(Drain(app).Where(evnt => evnt.kind == GamepadEventKind.Disconnected));
            Assert.Equal(changes[0].connection, removed.connection);
            uint replacement = module.context.Raw.AttachVirtualJoystick(&descriptor);
            Assert.NotEqual(0u, replacement);
            first = replacement;
            GamepadEvent restored = Assert.Single(Drain(app).Where(evnt => evnt.kind == GamepadEventKind.Connected));
            Assert.NotEqual(removed.connection, restored.connection);
        }
        finally
        {
            if (first != 0) Assert.True(module.context.DetachVirtualJoystick(first));
            Assert.True(module.context.DetachVirtualJoystick(second));
            _ = Drain(app);
        }
    }

    private static List<GamepadEvent> Drain(Sdl3PlatformApplication app)
    {
        List<GamepadEvent> result = [];
        while (app.PollEvent(out Event? evnt))
        {
            if (evnt is GamepadEvent gamepad) result.Add(gamepad);
        }
        return result;
    }
}
