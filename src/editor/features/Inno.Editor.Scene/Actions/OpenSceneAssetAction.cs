using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    "editor/open",
    priority: 200,
    description = "Opens the target scene asset in the scene workspace."
)]
internal sealed class OpenSceneAssetAction(IEditorSceneWorkspace workspace) : EditorAction<SceneAsset>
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
    protected override EditorActionAvailability Query(EditorActionContext<SceneAsset> context)
        => workspace.canPersist
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Scenes cannot be opened in this Editor session.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<SceneAsset> context)
    {
        GameScene scene = workspace.Open(context.target.assetPath.ToString());
        return EditorActionResult.Success(EditorObjectReference.Capture(scene));
    }
}
