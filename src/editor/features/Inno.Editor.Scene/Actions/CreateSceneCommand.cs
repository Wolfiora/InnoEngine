using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_CREATE_SCENE,
    transactional = true,
    description = "Creates a new empty scene in the Editor workspace."
)]
internal sealed class CreateSceneCommand(SceneEdits edits) : EditorAction
{
    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        GameScene scene = edits.CreateScene();
        return EditorActionResult.Success(EditorObjectReference.Capture(scene));
    }
}
