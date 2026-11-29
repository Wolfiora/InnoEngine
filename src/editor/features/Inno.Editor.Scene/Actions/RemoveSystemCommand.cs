using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_REMOVE_SYSTEM,
    priority: 100,
    transactional = true,
    description = "Removes the target game systems from their scene."
)]
internal sealed class RemoveSystemCommand(SceneEdits edits) : EditorAction<GameSystem>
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
    protected override EditorActionAvailability Query(EditorActionContext<GameSystem> context)
        => !context.target.isDestroyed
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The system has been destroyed.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameSystem> context)
        => edits.RemoveSystem(context.target)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The target could not be removed.");
}
