using System.Collections.Generic;
using Inno.Assets.Pipeline;
using Inno.Core.Input;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.FileBrowser;

[EditorAction(FileBrowserInteractionIDs.C_DELETE, priority: 100)]
[EditorMenu(FileBrowserInteractionIDs.C_DELETE, FileBrowserInteractionIDs.C_AREA, "Delete", order: 200)]
[EditorShortcut(FileBrowserInteractionIDs.C_DELETE, FileBrowserInteractionIDs.C_AREA, KeyCode.Delete)]
internal sealed class DeleteAssetCommand(AssetBrowserModule assets) : EditorAction<AssetFileEntry>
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
    protected override EditorActionState Query(EditorActionContext<AssetFileEntry> context)
    {
        AssetOperationValidation validation = assets.edits.ValidateDeleteSelection(context.editor, Targets(context));
        return validation.isValid ? EditorActionState.enabled : new EditorActionState(true, false, unavailableReason: validation.message);
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        assets.edits.DeleteSelection(context.editor, Targets(context));
        context.interactions.SetSelection((object? )null);
        return isActive ? EditorActionResult.Running() : EditorActionResult.Success();
    }

    private static IReadOnlyList<AssetFileEntry> Targets(EditorActionContext<AssetFileEntry> context)
    {
        if (!context.interactions.selection.Contains(context.target))
        {
            return[context.target];
        }
        List<AssetFileEntry> values = [];
        context.interactions.selection.CopyTargets(values);
        return values.Count == context.interactions.selection.count ? values : [];
    }
}
