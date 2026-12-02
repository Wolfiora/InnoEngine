using System.Linq;
using Inno.Editor.Interactions;
using Inno.Runtime;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    PlayModeInteractionIDs.C_STATE,
    description = "Reports the Play Mode state, pause, frame count, last failure, random seed, "
                  + "current output generation and exact references of the Play scenes."
)]
internal sealed class PlayModeStateQuery(EditorPlayModeModule playMode) : EditorQuery<EditorPlayModeSnapshot>
{
    /// <inheritdoc/>
    protected override EditorPlayModeSnapshot Capture(EditorQueryContext context)
    {
        RuntimeSession? session = playMode.session;
        return new EditorPlayModeSnapshot(
            playMode.state,
            playMode.isPaused,
            playMode.frameCount,
            playMode.lastFailure,
            session?.randomSeed,
            session is null
            ? []
            : session.scenes.loadedScenes.Select(EditorObjectReference.Capture).ToArray(),
            playMode.outputGeneration
        );
    }
}
