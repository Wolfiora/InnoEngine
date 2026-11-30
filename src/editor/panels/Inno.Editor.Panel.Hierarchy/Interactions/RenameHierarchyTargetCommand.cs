using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorAction(
    HierarchyInteractionIDs.C_RENAME_INPUT,
    description = "Starts inline renaming of the target in the Hierarchy panel."
)]
internal sealed class RenameHierarchyTargetCommand(SceneEdits edits) : EditorAction<EngineObject>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EngineObject> context)
        => edits.CanEdit(context.target) && context.target is GameObject or GameScene
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Only an object or scene in an editable scene can be renamed.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject> context)
        => EditorActionResult.Success(EditorObjectReference.Capture(context.target));
}
