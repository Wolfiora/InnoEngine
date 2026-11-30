using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_DELETE_GAME_OBJECT,
    priority: 100,
    transactional = true,
    description = "Deletes the target game objects and their children."
)]
internal sealed class DeleteGameObjectCommand(SceneEdits edits) : EditorAction<GameObject>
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
    protected override EditorActionAvailability Query(EditorActionContext<GameObject> context)
    {
        if (!context.target.isRuntimeValid)
        {
            return EditorActionAvailability.Unavailable("The object is no longer valid.");
        }
        GameObject[] targets = Targets(context);
        return targets.Length != 0
               && targets.All(edits.CanEdit)
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("Every selected object must belong to an editable scene.");
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameObject> context)
    {
        edits.DeleteGameObjects(Targets(context));
        return EditorActionResult.Success();
    }

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<GameObject> context)
        => context.target.isRuntimeValid ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

    private static GameObject[] Targets(EditorActionContext<GameObject> context)
        => context.targets.All(static target => target is GameObject) ? context.targets.Cast<GameObject>().ToArray() : [];
}
