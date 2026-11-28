using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.C_SET_ENABLED, transactional = true)]
internal sealed class SetSystemEnabledAction(SceneEdits edits) : EditorAction<GameSystem, bool>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<GameSystem, bool> context)
        => context.targets.Count == 1 && context.target is not MissingGameSystem && edits.CanEdit(context.target)
           ? EditorActionState.enabled
           : EditorActionState.disabled;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameSystem, bool> context)
    {
        _ = edits.ChangeProperty(
            context.target,
            nameof(GameSystem.enabled),
            () => context.target.enabled = context.argument,
            context.argument ? "Enable GameSystem" : "Disable GameSystem"
        );
        return EditorActionResult.Success();
    }
}
