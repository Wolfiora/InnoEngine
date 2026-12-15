using System.Linq;
using Inno.Audio;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

[StableTypeID("b90dfab9-cce8-4bf8-ba80-d8a38191b2b4")]
public sealed class PlayCounterSystem : GameSystem
{
    [SerializableProperty]
    public int count { get; set; }

    [SerializableProperty]
    public bool keyDown { get; set; }

    [SerializableProperty]
    public bool gamepadSouthDown { get; set; }

    [SerializableProperty]
    public bool readAudioState { get; set; }

    [SerializableProperty]
    public bool audioIsMuted { get; set; }

    protected override void OnUpdate()
    {
        keyDown = Inno.Input.Input.IsKeyDown(KeyCode.A);
        gamepadSouthDown = Inno.Input.Input.snapshot.devices.Any(static device
            => (
                device.typeID == Gamepad.TYPE_ID
                && device.controls.TryGetValue(nameof(GamepadControl.South), out double value) && value == 1
            ));
        if (readAudioState)
        {
            audioIsMuted = Inno.Audio.Audio.deviceState == AudioDeviceState.Muted;
        }
        count++;
    }
}
