using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Inspector;

[EditorAction(InspectorInteractionIDs.C_RESET_COMPONENT, priority: 100)]
[EditorMenu(InspectorInteractionIDs.C_RESET_COMPONENT, InspectorInteractionIDs.C_COMPONENT_AREA, "Reset Component", order: 100)]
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
    protected override EditorActionState Query(EditorActionContext<GameComponent> context)
        => !context.target.isDestroyed
           && context.target is not MissingGameComponent ? EditorActionState.enabled : EditorActionState.disabled;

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
        edits.ResetComponent(context.target);
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
