using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(HierarchyInteractionIDs.C_CREATE_GAME_OBJECT)]
[EditorMenu(HierarchyInteractionIDs.C_CREATE_GAME_OBJECT, HierarchyInteractionIDs.C_AREA, "Create/Empty GameObject", order: 200)]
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
    protected override EditorActionState Query(EditorActionContext<GameScene> context)
        => context.target.isLoaded
           ? edits.CanEdit(context.target) ? EditorActionState.enabled : EditorActionState.disabled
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
    protected override EditorActionResult Execute(EditorActionContext<GameScene> context)
    {
        GameObject created = edits.CreateGameObject(context.target);
        EditorInteraction interaction = context.interactions.For(HierarchyInteractionIDs.C_AREA, created);
        _ = interaction.Select();
        _ = interaction.Execute(HierarchyInteractionIDs.C_RENAME);
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
