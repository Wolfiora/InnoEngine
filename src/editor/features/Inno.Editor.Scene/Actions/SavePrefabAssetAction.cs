using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SAVE_PREFAB_ASSET,
    description = "Saves the target game object as a new prefab asset in a project folder."
)]
internal sealed class SavePrefabAssetAction(IEditorSceneWorkspace workspace) : EditorAction<GameObject, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, string> context)
        => workspace.canPersist && context.targets.Count == 1 && context.target.isRuntimeValid
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one object in a scene that can be persisted.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        string path = workspace.SavePrefab(context.target, context.argument);
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { [SceneActionIDs.C_PATH_VALUE] = path });
    }
}
