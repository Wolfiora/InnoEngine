using System;
using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(SceneActionIDs.C_SAVE, description = "Saves the modified scenes and prefabs in the Editor workspace.")]
[EditorMenu(SceneActionIDs.C_SAVE, "editor/main-menu", "File/Save", order: 100)]
[EditorShortcut(SceneActionIDs.C_SAVE, KeyCode.S, primary: true)]
internal sealed class SaveCommand(
    IEditorSceneWorkspace workspace,
    LogRouter logs
) : EditorAction
{
    private readonly Logger m_log = (logs ?? throw new ArgumentNullException(nameof(logs))).CreateLogger<SaveCommand>();

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext context)
        => workspace.canPersist
           && workspace.activeScene is not null
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("No active scene can be saved in this Editor session.");

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        try
        {
            IReadOnlyList<GameScene> scenes = workspace.scenes;
            for (int i = 0; i < scenes.Count; i++)
            {
                _ = workspace.Save(scenes[i], string.Empty);
            }
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Failed to save open scenes: {0}", [exception]);
            return EditorActionResult.Failure(EditorActionStatus.Failed, "Saving open scenes failed: " + exception.Message);
        }
        return EditorActionResult.Success();
    }
}
