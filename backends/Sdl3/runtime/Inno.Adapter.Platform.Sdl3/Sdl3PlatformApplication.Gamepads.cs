using System;
using System.Collections.Generic;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Native.Sdl3;

namespace Inno.Adapter.Platform.Sdl3;

public sealed unsafe partial class Sdl3PlatformApplication
{
    private readonly Dictionary<uint, (nint handle, Guid connection)> m_gamepads = [];

    private bool TryTranslateGamepad(
        ref SDLEvent native,
        out Event? result
    ) {
        result = null;
        switch ((SDLEventType)native.Type)
        {
            case SDLEventType.GamepadAdded:
                if (m_gamepads.ContainsKey(native.Gdevice.Which)) return false;
                SDLGamepad* handle = m_api.Raw.OpenGamepad(native.Gdevice.Which);
                if (handle is null)
                {
                    throw new InvalidOperationException(windowOperations.text.ReadError() ?? "The gamepad could not be opened.");
                }
                Guid connection = Guid.NewGuid();
                m_gamepads.Add(native.Gdevice.Which, ((nint)handle, connection));
                result = new GamepadEvent(connection, GamepadEventKind.Connected);
                return true;
            case SDLEventType.GamepadRemoved:
                if (!m_gamepads.Remove(native.Gdevice.Which, out var removed)) return false;
                m_api.Raw.CloseGamepad((SDLGamepad*)removed.handle);
                result = new GamepadEvent(removed.connection, GamepadEventKind.Disconnected);
                return true;
            case SDLEventType.GamepadAxisMotion:
                if (!m_gamepads.TryGetValue(native.Gaxis.Which, out var axisDevice)) return false;
                GamepadControl? axis = TranslateAxis((SDLGamepadAxis)native.Gaxis.Axis);
                if (axis is null) return false;
                double value = native.Gaxis.Value / (native.Gaxis.Value < 0 ? 32768.0 : 32767.0);
                if (axis >= GamepadControl.LeftTrigger) value = Math.Max(0, value);
                result = new GamepadEvent(axisDevice.connection, GamepadEventKind.ValueChanged, axis.Value, value);
                return true;
            case SDLEventType.GamepadButtonDown:
            case SDLEventType.GamepadButtonUp:
                if (!m_gamepads.TryGetValue(native.Gbutton.Which, out var buttonDevice)) return false;
                GamepadControl? button = TranslateButton((SDLGamepadButton)native.Gbutton.Button);
                if (button is null) return false;
                result = new GamepadEvent(
                    buttonDevice.connection,
                    GamepadEventKind.ValueChanged,
                    button.Value,
                    (SDLEventType)native.Type == SDLEventType.GamepadButtonDown ? 1 : 0
                );
                return true;
            default:
                return false;
        }
    }

    private void RetireGamepads()
    {
        foreach (var device in m_gamepads.Values)
        {
            m_api.Raw.CloseGamepad((SDLGamepad*)device.handle);
        }
        m_gamepads.Clear();
    }

    private static GamepadControl? TranslateAxis(SDLGamepadAxis axis)
        => axis switch
    {
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_LEFTX => GamepadControl.LeftX,
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_LEFTY => GamepadControl.LeftY,
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_RIGHTX => GamepadControl.RightX,
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_RIGHTY => GamepadControl.RightY,
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_LEFT_TRIGGER => GamepadControl.LeftTrigger,
        SDLGamepadAxis.SDL_GAMEPAD_AXIS_RIGHT_TRIGGER => GamepadControl.RightTrigger,
        _ => null
    };

    private static GamepadControl? TranslateButton(SDLGamepadButton button)
        => button switch
    {
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_SOUTH => GamepadControl.South,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_EAST => GamepadControl.East,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_WEST => GamepadControl.West,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_NORTH => GamepadControl.North,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_BACK => GamepadControl.Back,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_GUIDE => GamepadControl.Guide,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_START => GamepadControl.Start,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_LEFT_STICK => GamepadControl.LeftStick,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_STICK => GamepadControl.RightStick,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_LEFT_SHOULDER => GamepadControl.LeftShoulder,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER => GamepadControl.RightShoulder,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_DPAD_UP => GamepadControl.DPadUp,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_DPAD_DOWN => GamepadControl.DPadDown,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_DPAD_LEFT => GamepadControl.DPadLeft,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_DPAD_RIGHT => GamepadControl.DPadRight,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC1 => GamepadControl.Misc1,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1 => GamepadControl.RightPaddle1,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE1 => GamepadControl.LeftPaddle1,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2 => GamepadControl.RightPaddle2,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_LEFT_PADDLE2 => GamepadControl.LeftPaddle2,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_TOUCHPAD => GamepadControl.Touchpad,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC2 => GamepadControl.Misc2,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC3 => GamepadControl.Misc3,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC4 => GamepadControl.Misc4,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC5 => GamepadControl.Misc5,
        SDLGamepadButton.SDL_GAMEPAD_BUTTON_MISC6 => GamepadControl.Misc6,
        _ => null
    };
}
