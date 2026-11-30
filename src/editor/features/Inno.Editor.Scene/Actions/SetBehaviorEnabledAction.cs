using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_ENABLED,
    transactional = true,
    description = "Enables or disables the target components."
)]
internal sealed class SetBehaviorEnabledAction(SceneEdits edits) : EditorAction<GameBehavior, bool>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameBehavior, bool> context)
        => context.targets.Count == 1 && edits.CanEdit(context.target)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one behavior in an editable scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameBehavior, bool> context)
    {
        _ = edits.ChangeProperty(
            context.target,
            nameof(GameBehavior.enabled),
            () => context.target.enabled = context.argument,
            context.argument ? "Enable GameBehavior" : "Disable GameBehavior"
        );
        return EditorActionResult.Success();
    }
}
