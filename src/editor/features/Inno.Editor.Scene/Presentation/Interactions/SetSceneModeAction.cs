using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("scene/set-mode", description = "Selects a mode in a specific viewport and scene.")]
internal sealed class SetSceneModeAction(SceneQueries queries) : EditorArgumentAction<SceneViewChoice>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<SceneViewChoice> context)
    {
        SceneViewChoice choice = context.argument;
        SceneViewport view = queries.GetViewport(choice.viewportID);
        if (view.sceneID.GetValueOrDefault() != choice.sceneID)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The active scene changed.");
        }
        if (!view.modes.Any(item => item.id == choice.id))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Unknown scene mode.");
        }
        view.SelectMode(choice.id);
        return (view.modeID ?? string.Empty) == choice.id
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The mode could not be activated.");
    }
}
