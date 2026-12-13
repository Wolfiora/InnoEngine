using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    PlayModeInteractionIDs.STATE,
    description = "Reports the Play Mode state, pause, frame count, last failure, random seed, "
                  + "current output generation and exact references of the Play scenes."
)]
internal sealed class PlayModeStateQuery(EditorPlayModeModule playMode) : EditorQuery<EditorPlayModeSnapshot>
{
    /// <inheritdoc/>
    protected override EditorPlayModeSnapshot Capture(EditorQueryContext context)
    {
        ScriptExecutionWorldState? state = playMode.world?.ReadState();
        return new EditorPlayModeSnapshot(
            playMode.state,
            playMode.isPaused,
            state?.frameCount ?? playMode.frameCount,
            playMode.lastFailure,
            state?.randomSeed ?? playMode.session?.randomSeed,
            playMode.PresentedScenes(state?.sceneIDs).Select(static target => new EditorObjectReference(target)).ToArray(),
            playMode.outputGeneration
        );
    }
}
