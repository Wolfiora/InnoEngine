using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Panel.Inspector;

[EditorAction(InspectorInteractionIDs.C_ADD_SYSTEM, InspectorInteractionIDs.C_SYSTEM_AREA)]
internal sealed class AddSystemCommand(
    SceneEdits edits,
    TypeCatalog types
) : EditorAction<GameScene, TypeRef>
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
    protected override EditorActionState Query(EditorActionContext<GameScene, TypeRef> context)
        => context.target.isLoaded && context.argument.IsValid(types)
           ? EditorActionState.enabled
           : EditorActionState.hidden;

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, TypeRef> context)
    {
        GameSystem created = edits.AddSystem(context.target, context.argument.Resolve(types));
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
