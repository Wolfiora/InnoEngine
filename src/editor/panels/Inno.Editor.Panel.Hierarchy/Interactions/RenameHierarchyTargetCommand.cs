using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(HierarchyInteractionIDs.C_RENAME_INPUT)]
internal sealed class RenameHierarchyTargetCommand(SceneEdits edits) : EditorAction<EngineObject>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionContext<EngineObject> context)
        => edits.CanEdit(context.target) && context.target is GameObject or GameScene
           ? EditorActionState.enabled
           : EditorActionState.disabled;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject> context)
        => EditorActionResult.Success(EditorObjectReference.Capture(context.target));
}
