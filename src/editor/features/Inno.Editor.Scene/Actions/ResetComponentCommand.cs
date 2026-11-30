using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_RESET_COMPONENT,
    priority: 100,
    transactional = true,
    description = "Resets the target components to their default property values."
)]
internal sealed class ResetComponentCommand(SceneEdits edits) : EditorAction<GameComponent>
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
           && context.targets.All(target => (
               target is GameComponent component && component is not MissingGameComponent && edits.CanEdit(component)
           ))
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Every target must be an available component in an editable scene.");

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
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Reset Components");
        foreach (GameComponent component in context.targets.Cast<GameComponent>())
        {
            context.cancellationToken.ThrowIfCancellationRequested();
            edits.ResetComponent(component);
        }
        transaction.Commit();
        return EditorActionResult.Success();
    }
}
