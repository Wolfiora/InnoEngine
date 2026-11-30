using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_ENABLED,
    transactional = true,
    description = "Enables or disables the target game systems."
)]
internal sealed class SetSystemEnabledAction(SceneEdits edits) : EditorAction<GameSystem, bool>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameSystem, bool> context)
        => context.targets.Count == 1 && context.target is not MissingGameSystem && edits.CanEdit(context.target)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one available system in an editable scene.");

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
