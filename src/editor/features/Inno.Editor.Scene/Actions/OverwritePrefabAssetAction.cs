using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_OVERWRITE_PREFAB_ASSET,
    description = "Overwrites an existing prefab asset with the target game object while keeping the asset identity."
)]
internal sealed class OverwritePrefabAssetAction(IEditorSceneWorkspace workspace) : EditorAction<GameObject, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, string> context)
    {
        if (!workspace.canPersist || context.targets.Count != 1 || !context.target.isRuntimeValid)
        {
            return EditorActionAvailability.Unavailable("Select exactly one object in a scene that can be persisted.");
        }
        return workspace.CanOverwritePrefab(context.argument)
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("The destination must be an existing writable prefab asset.");
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, string> context)
    {
        string path = workspace.OverwritePrefab(context.target, context.argument);
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { [SceneActionIDs.C_PATH_VALUE] = path });
    }
}
