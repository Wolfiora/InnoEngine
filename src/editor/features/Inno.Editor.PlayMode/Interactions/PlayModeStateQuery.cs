using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    PlayModeInteractionIDs.STATE,
    description = "Reports the Play Mode state, pause, frame count, last failure, random seed, "
                  + "current output generation and exact references of the Play scenes."
)]
internal sealed class PlayModeStateQuery(
    EditorPlayModeModule playMode,
    SceneQueries queries
) : EditorQuery<EditorPlayModeSnapshot>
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
            state?.randomSeed,
            state is not null
            ? queries.GetScenes(count: 1000).Select(static scene => scene.reference).ToArray()
            : [],
            playMode.outputGeneration
        ) { sessionID = playMode.world?.active?.sessionID ?? System.Guid.Empty };
    }
}
