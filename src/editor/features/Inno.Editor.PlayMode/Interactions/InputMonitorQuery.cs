using Inno.Editor.Interactions;
using Inno.Input;
using Inno.Input.Runtime;

namespace Inno.Editor.PlayMode;

[EditorQuery("input/monitor", description = "Reports the latest Play input device and action snapshot.")]
internal sealed class InputMonitorQuery(EditorPlayModeModule playMode) : EditorQuery<EditorInputMonitor>
{
    protected override EditorInputMonitor Capture(EditorQueryContext context)
    {
        InputRuntime? runtime = playMode.isPlaying ? playMode.session?.subsystems.GetRequiredSubsystem<InputRuntime>() : null;
        return new EditorInputMonitor(runtime?.snapshot ?? InputSnapshot.empty, runtime?.actions ?? InputActionFrame.empty);
    }
}
