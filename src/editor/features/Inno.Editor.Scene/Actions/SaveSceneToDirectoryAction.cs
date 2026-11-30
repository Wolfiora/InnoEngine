using System.Collections.Generic;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_SAVE_SCENE_TO_DIRECTORY,
    description = "Saves the target scene as a new scene asset in a project folder."
)]
internal sealed class SaveSceneToDirectoryAction(IEditorSceneWorkspace workspace) : EditorAction<GameScene, string>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameScene, string> context)
        => workspace.canPersist && context.targets.Count == 1 && context.target.isLoaded
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select exactly one loaded scene that can be persisted.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameScene, string> context)
    {
        string path = workspace.SaveToDirectory(context.target, context.argument);
        return EditorActionResult.SuccessWithValues(
            new Dictionary<string, string> { [SceneActionIDs.C_PATH_VALUE] = path },
            EditorObjectReference.Capture(context.target)
        );
    }
}
