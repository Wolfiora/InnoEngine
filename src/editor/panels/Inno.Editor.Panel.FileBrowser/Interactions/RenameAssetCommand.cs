using Inno.Assets.Pipeline;
using Inno.Core.Input;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.FileBrowser;

[EditorAction(
    FileBrowserInteractionIDs.C_RENAME_INPUT,
    description = "Starts inline renaming of the target asset in the File Browser."
)]
[EditorMenu(FileBrowserInteractionIDs.C_RENAME_INPUT, FileBrowserInteractionIDs.C_AREA, "Rename", order: 100)]
[EditorShortcut(FileBrowserInteractionIDs.C_RENAME_INPUT, FileBrowserInteractionIDs.C_AREA, KeyCode.F2)]
internal sealed class RenameAssetCommand : EditorAction<AssetFileEntry>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
        => context.target.isReadOnly ? EditorActionAvailability.Unavailable("The asset is read-only.") : EditorActionAvailability.available;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
        => EditorActionResult.Success(EditorObjectReference.Capture(context.target));
}
