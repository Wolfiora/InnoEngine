using System;
using Inno.Core.Input;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(HierarchyInteractionIDs.C_RENAME, priority: 100)]
[EditorMenu(HierarchyInteractionIDs.C_RENAME, HierarchyInteractionIDs.C_AREA, "Rename", order: 200)]
[EditorShortcut(HierarchyInteractionIDs.C_RENAME, HierarchyInteractionIDs.C_AREA, KeyCode.F2)]
internal sealed class RenameHierarchyTargetCommand(SceneEdits edits) : EditorPresentationAction<EngineObject, InlineRenamePresentation>
{
    private string m_buffer = string.Empty;
    private bool m_requestFocus;
    private string m_originalName = string.Empty;

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionState Query(EditorActionContext<EngineObject> context)
        => IsAvailable(context.target)
           ? edits.CanEdit(context.target) ? EditorActionState.enabled : EditorActionState.disabled
           : EditorActionState.hidden;

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject> context)
    {
        if (!TryGetName(context.target, out string name))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The target does not expose an editable name.");
        }
        Activate(context);
        m_buffer = name;
        m_originalName = name;
        m_requestFocus = true;
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }

    /// <summary>
    /// Presents this action through the current editor interaction surface.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    protected override bool Present(EditorActionContext<EngineObject, InlineRenamePresentation> context)
    {
        if (activeTarget is not EngineObject target)
        {
            return false;
        }
        InlineRenamePresentation presentation = context.argument;
        InlineRenameResult result = EditorUI.current.widgets.InlineRename(
            presentation.id,
            ref m_buffer,
            ref m_requestFocus,
            presentation.rowHeight,
            presentation.bufferSize,
            presentation.width
        );
        if (result == InlineRenameResult.Cancel)
        {
            Cancel();
            return true;
        }

        if (result is InlineRenameResult.FocusLost or InlineRenameResult.Commit)
        {
            CommitName();
        }
        return true;
    }

    /// <summary>
    /// Commits the interaction after editing completes successfully.
    /// </summary>
    protected override void OnCompleted() => ClearState();

    /// <summary>
    /// Cancels the interaction without committing its pending value.
    /// </summary>
    protected override void OnCancelled() => ClearState();

    /// <summary>
    /// Cancels pending presentation state when its editor surface disappears.
    /// </summary>
    protected override void OnPresentationLost()
    {
        if (activeTarget is not EngineObject target || !IsAvailable(target))
        {
            Cancel();
            return;
        }

        CommitName();
    }

    private void CommitName()
    {
        if (activeTarget is not EngineObject target)
        {
            return;
        }
        string fallback = target is GameScene ? "Scene" : "GameObject";
        string name = string.IsNullOrWhiteSpace(m_buffer) ? fallback : m_buffer.Trim();
        if (!string.Equals(m_originalName, name, StringComparison.Ordinal))
        {
            switch (target)
            {
                case GameScene scene:
                    edits.RenameScene(scene, name);
                    break;
                case GameObject gameObject:
                    edits.RenameGameObject(gameObject, name);
                    break;
            }
        }

        Complete();
    }

    private void ClearState()
    {
        m_buffer = string.Empty;
        m_requestFocus = false;
        m_originalName = string.Empty;
    }

    private static bool IsAvailable(EngineObject target)
        => target switch
    {
        GameScene scene => scene.isLoaded && !scene.isDestroyed,
        GameObject gameObject => gameObject.isRuntimeValid,
        _ => false
    };

    private static bool TryGetName(
        EngineObject target,
        out string name
    ) {
        name = target switch
        {
            GameScene scene when IsAvailable(scene) => scene.name,
            GameObject gameObject when IsAvailable(gameObject) => gameObject.name,
            _ => string.Empty
        };
        return name.Length > 0 || IsAvailable(target);
    }
}
