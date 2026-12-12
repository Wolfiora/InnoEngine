using System;
using System.Collections.Frozen;
using Inno.Editor.Interactions;
using Inno.Input;
using Inno.Input.Runtime;

namespace Inno.Editor.PlayMode;

[EditorQuery("input/monitor", description = "Reports the latest Play input device and action snapshot.")]
internal sealed class InputMonitorQuery(EditorPlayModeModule playMode) : EditorQuery<EditorInputMonitor>
{
    /// <inheritdoc/>
    protected override EditorInputMonitor Capture(EditorQueryContext context)
    {
        InputRuntime? runtime = playMode.isPlaying ? playMode.session?.subsystems.GetRequiredSubsystem<InputRuntime>() : null;
        InputSnapshot raw = runtime?.snapshot ?? InputSnapshot.empty;
        InputActionFrame actions = runtime?.actions ?? InputActionFrame.empty;
        return new EditorInputMonitor(
            raw.frameIndex,
            raw.keysPressed,
            raw.mouseButtonsPressed,
            raw.mousePosition.x,
            raw.mousePosition.y,
            raw.devices,
            actions.actions.ToFrozenDictionary(
                static action => action.Key,
                static action => (
                    new EditorInputActionReading(
                        action.Value.kind,
                        action.Value.value.x,
                        action.Value.value.y,
                        action.Value.pressed,
                        action.Value.released
                    )
                ),
                StringComparer.Ordinal
            ),
            actions.edges,
            actions.diagnostics
        );
    }
}
