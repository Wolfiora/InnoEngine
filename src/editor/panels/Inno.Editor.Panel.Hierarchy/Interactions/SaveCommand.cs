using System;
using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(HierarchyInteractionIDs.C_SAVE)]
[EditorMenu(HierarchyInteractionIDs.C_SAVE, HierarchyInteractionIDs.C_MAIN_MENU_AREA, "File/Save", order: 100)]
[EditorShortcut(HierarchyInteractionIDs.C_SAVE, KeyCode.S, primary: true)]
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
    protected override EditorActionState Query(EditorActionContext context)
        => workspace.canPersist
           && workspace.activeScene is not null ? EditorActionState.enabled : EditorActionState.disabled;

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
                _ = workspace.Save(scenes[i], context.editor.projectDirectory);
            }
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Failed to save open scenes: {0}", [exception]);
            return EditorActionResult.Failure(EditorActionStatus.Failed, "Saving open scenes failed: " + exception.Message);
        }
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }
}
