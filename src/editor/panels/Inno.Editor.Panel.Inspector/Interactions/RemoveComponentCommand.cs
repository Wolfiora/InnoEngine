using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Panel.Inspector;

[EditorAction(InspectorInteractionIDs.C_REMOVE_COMPONENT, priority: 100)]
[EditorMenu(InspectorInteractionIDs.C_REMOVE_COMPONENT, InspectorInteractionIDs.C_COMPONENT_AREA, "Remove Component", order: 200)]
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
    protected override EditorActionState Query(EditorActionContext<GameComponent> context)
        => context.target is not Transform ? EditorActionState.enabled : EditorActionState.disabled;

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
        => context.target is not Transform && edits.RemoveComponent(context.target)
           ? EditorActionResult.Success()
           : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The target could not be removed.");
}
