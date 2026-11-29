using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_SCENE_INDEX,
    transactional = true,
    description = "Moves the target scene to another position in the workspace scene order."
)]
internal sealed class SetSceneIndexAction(
    SceneEdits edits,
    IEditorSceneWorkspace workspace
) : EditorAction<GameScene, int>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameScene, int> context)
        => context.targets.Count == 1 && context.target.isLoaded
           && context.argument >= 0 && context.argument < workspace.scenes.Count
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one loaded scene and an index within the loaded scenes.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, int> context)
    {
        edits.SetSceneIndex(context.target, context.argument);
        return EditorActionResult.Success(EditorObjectReference.Capture(context.target));
    }
}
