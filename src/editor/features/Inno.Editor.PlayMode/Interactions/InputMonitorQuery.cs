using System;
using System.Collections.Frozen;
using Inno.Editor.Interactions;
using Inno.Input;

namespace Inno.Editor.PlayMode;

[EditorQuery("input/monitor", description = "Reports the latest Play input device and action snapshot.")]
internal sealed class InputMonitorQuery(EditorPlayModeLoop playMode) : EditorQuery<EditorInputMonitor>
{
    /// <inheritdoc/>
    protected override EditorInputMonitor Capture(EditorQueryContext context)
    {
        InputSnapshot raw = playMode.inputSnapshot;
        InputActionFrame actions = playMode.inputActions;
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
            raw != InputSnapshot.empty && playMode.execution is not null
            ? ["Action readings are unavailable for isolated Play."]
            : actions.diagnostics
        );
    }
}
