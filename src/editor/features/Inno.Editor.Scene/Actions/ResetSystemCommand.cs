using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_RESET_SYSTEM,
    priority: 100,
    transactional = true,
    description = "Resets the target game systems to their default property values."
)]
internal sealed class ResetSystemCommand(SceneEdits edits) : EditorAction<GameSystem>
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
           && context.target is not MissingGameSystem
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Only an available, undestroyed system can be reset.");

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
    {
        edits.ResetSystem(context.target);
        return EditorActionResult.Success();
    }
}
