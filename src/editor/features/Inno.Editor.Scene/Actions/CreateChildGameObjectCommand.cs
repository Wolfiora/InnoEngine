using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_CREATE_CHILD,
    transactional = true,
    description = "Creates an empty child game object under the target game object."
)]
internal sealed class CreateChildGameObjectCommand(SceneEdits edits) : EditorAction<GameObject>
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
        => context.target.isRuntimeValid
           ? edits.CanEdit(context.target)
             ? EditorActionAvailability.available
             : EditorActionAvailability.Unavailable("The parent object belongs to a read-only scene.")
           : EditorActionAvailability.Unavailable("The parent object is no longer valid.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<GameObject> context)
        => context.target.isRuntimeValid ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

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
        GameObject child = edits.CreateGameObject(context.target.scene, context.target.transform);
        return EditorActionResult.Success(EditorObjectReference.Capture(child));
    }
}
