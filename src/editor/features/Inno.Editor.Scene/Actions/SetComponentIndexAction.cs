using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_COMPONENT_INDEX,
    transactional = true,
    description = "Moves the target component to another position on its game object."
)]
internal sealed class SetComponentIndexAction(SceneEdits edits) : EditorAction<GameComponent, int>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameComponent, int> context)
        => context.targets.Count == 1 && edits.CanEdit(context.target)
           && context.argument >= 0 && context.argument < context.target.gameObject.GetComponents().Count
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one editable component and an index within its object.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameComponent, int> context)
    {
        edits.SetComponentIndex(context.target, context.argument);
        return EditorActionResult.Success();
    }
}
