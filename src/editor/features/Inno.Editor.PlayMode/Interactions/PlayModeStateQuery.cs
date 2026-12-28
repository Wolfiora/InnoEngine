using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    PlayModeInteractionIDs.STATE,
    description = "Reports the Play Mode state, pause, frame count, last failure, random seed, "
                  + "current output generation or why the output is unavailable, and exact references of the Play scenes."
)]
internal sealed class PlayModeStateQuery(
    EditorPlayModeModule playMode,
    SceneQueries queries
) : EditorQuery<EditorPlayModeSnapshot>
{
    /// <inheritdoc/>
    protected override EditorPlayModeSnapshot Capture(EditorQueryContext context)
    {
        ScriptExecutionIdentity? identity = playMode.world?.active;
        return new EditorPlayModeSnapshot(
            playMode.state,
            playMode.isPaused,
            playMode.frameCount,
            playMode.lastFailure,
            identity.HasValue ? playMode.randomSeed : null,
            identity.HasValue
            ? queries.GetScenes(count: 1000).Select(static scene => scene.reference).ToArray()
            : [],
            playMode.outputGeneration
        )
        {
            sessionID = identity?.sessionID ?? System.Guid.Empty,
            outputUnavailableReason = playMode.outputUnavailableReason
        };
    }
}
