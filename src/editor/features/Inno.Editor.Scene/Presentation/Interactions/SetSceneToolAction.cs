using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("scene/set-tool", description = "Selects a tool in a specific viewport and scene.")]
internal sealed class SetSceneToolAction(SceneQueries queries) : EditorArgumentAction<SceneViewChoice>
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
        if (choice.id.Length != 0 && !view.tools.Any(item => item.id == choice.id))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Unknown scene tool.");
        }
        view.SelectTool(choice.id.Length == 0 ? null : choice.id);
        return (view.toolID ?? string.Empty) == choice.id
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The tool could not be activated.");
    }
}
