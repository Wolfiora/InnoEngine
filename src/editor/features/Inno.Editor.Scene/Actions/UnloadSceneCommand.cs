using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_UNLOAD_SCENE,
    priority: 100,
    transactional = true,
    description = "Unloads the target scene from the Editor workspace."
)]
internal sealed class UnloadSceneCommand(SceneEdits edits) : EditorAction<GameScene>
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext<GameScene> context)
        => context.target is { isLoaded: true, isDestroyed: false }
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The scene is not loaded.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
    {
        if (!edits.CloseScene(context.target))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The scene could not be closed.");
        }
        return EditorActionResult.Success();
    }
}
