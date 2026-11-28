using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(HierarchyInteractionIDs.C_OPEN, priority: 200)]
internal sealed class OpenPrefabAssetAction(
    IEditorSceneWorkspace workspace,
    SceneEdits edits
) : EditorAction<PrefabAsset, string>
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
    protected override EditorActionState Query(EditorActionContext<PrefabAsset, string> context)
        => workspace.canPersist && workspace.activeScene is not null
           ? EditorActionState.enabled
           : EditorActionState.disabled;

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<PrefabAsset, string> context)
    {
        GameScene? scene = workspace.activeScene;
        if (scene is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "There is no active editable scene.");
        }
        GameObject instance = edits.InstantiatePrefab(context.target, scene);
        _ = context.interactions.For(HierarchyInteractionIDs.C_AREA, instance).Select();
        return EditorActionResult.Success(EditorObjectReference.Capture(instance));
    }
}
