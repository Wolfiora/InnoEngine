using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_REMOVE_COMPONENT,
    priority: 100,
    transactional = true,
    description = "Removes the target components from their game objects."
)]
internal sealed class RemoveComponentCommand(SceneEdits edits) : EditorAction<GameComponent>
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
    protected override EditorActionAvailability Query(EditorActionContext<GameComponent> context)
        => context.targets.Count > 0
           && context.targets.All(target => target is GameComponent component && component is not Transform && edits.CanEdit(component))
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable(
               "Every target must be a removable component in an editable scene; Transform cannot be removed."
           );

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameComponent> context)
    {
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Remove Components");
        foreach (GameComponent component in context.targets.Cast<GameComponent>())
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            if (!edits.RemoveComponent(component))
            {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "A selected component could not be removed.");
            }
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
