using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SET_SYSTEM_INDEX,
    transactional = true,
    description = "Moves the target game system to another position in its scene."
)]
internal sealed class SetSystemIndexAction(
    SceneEdits edits,
    IEditorSceneWorkspace workspace
) : EditorAction<GameSystem, int>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameSystem, int> context)
        => context.targets.Count == 1 && edits.CanEdit(context.target)
           && FindOwner(context.target) is GameScene scene && context.argument >= 0 && context.argument < scene.GetSystems().Count
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one editable system and an index within its scene.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameSystem, int> context)
    {
        GameScene? scene = FindOwner(context.target);
        if (scene is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The system no longer belongs to a loaded scene.");
        }
        edits.SetSystemIndex(scene, context.target, context.argument);
        return EditorActionResult.Success();
    }

    private GameScene? FindOwner(GameSystem system) => workspace.scenes.FirstOrDefault(scene => scene.GetSystems().Contains(system));
}
