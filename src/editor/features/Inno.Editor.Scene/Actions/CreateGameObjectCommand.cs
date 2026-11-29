using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_CREATE_GAME_OBJECT,
    transactional = true,
    description = "Creates an empty root game object in the target or active scene."
)]
internal sealed class CreateGameObjectCommand(SceneEdits edits) : EditorAction<GameScene>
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
        => context.target.isLoaded
           ? edits.CanEdit(context.target)
             ? EditorActionAvailability.available
             : EditorActionAvailability.Unavailable("The scene is read-only.")
           : EditorActionAvailability.Unavailable("The scene is not loaded.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<GameScene> context)
        => context.target.isLoaded ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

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
        GameObject created = edits.CreateGameObject(context.target);
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
