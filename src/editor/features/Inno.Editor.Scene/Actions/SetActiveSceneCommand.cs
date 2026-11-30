using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_ACTIVE_SCENE,
    description = "Makes the target scene the active scene for new objects."
)]
internal sealed class SetActiveSceneCommand(IEditorSceneWorkspace workspace) : EditorAction<GameScene>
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
           ? ReferenceEquals(context.target, workspace.activeScene)
             ? EditorActionAvailability.Unavailable("The scene is already active.")
             : EditorActionAvailability.available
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
        workspace.SetActiveScene(context.target);
        return EditorActionResult.Success();
    }
}
