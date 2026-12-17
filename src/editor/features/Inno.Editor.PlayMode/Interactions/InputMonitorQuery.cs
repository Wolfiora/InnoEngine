using System.Collections.Frozen;
using Inno.Editor.Interactions;
using Inno.Input;

namespace Inno.Editor.PlayMode;

[EditorQuery("input/monitor", description = "Reports the latest Play input device snapshot.")]
internal sealed class InputMonitorQuery(EditorPlayModeLoop playMode) : EditorQuery<EditorInputMonitor>
{
    /// <inheritdoc/>
    protected override EditorInputMonitor Capture(EditorQueryContext context)
    {
        InputSnapshot raw = playMode.inputSnapshot;
        return new EditorInputMonitor(
            raw.frameIndex,
            raw.keysPressed,
            raw.mouseButtonsPressed,
            raw.mousePosition.x,
            raw.mousePosition.y,
            raw.devices,
            FrozenDictionary<string, EditorInputActionReading>.Empty,
            [],
            raw == InputSnapshot.empty ? [] : ["Action readings are unavailable for isolated Play."]
        );
    }
}
