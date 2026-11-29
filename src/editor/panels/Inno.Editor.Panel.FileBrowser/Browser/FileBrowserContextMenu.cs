using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;

using static Inno.Editor.Panel.FileBrowser.FileBrowserUtility;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.FileBrowser;

internal sealed class FileBrowserContextMenu(
    AssetBrowserModule assets,
    FileBrowserRename rename
) {
    internal void DrawEntry(
        EditorContext context,
        string id,
        string relativePath,
        FileBrowserPresentation presentation
    ) {
        if (!assets.edits.pipeline.TryGetFileSystemEntry(AssetPath.Parse(relativePath), out AssetFileEntry entry))
        {
            return;
        }
        if (Gui.IsItemClicked(ImGuiMouseButton.Right) && !assets.edits.interactions.selection.Contains(entry))
        {
            _ = assets.edits.interactions.For("editor/global", entry).Select();
        }
        string creationDirectory = entry.isDirectory ? entry.assetPath.ToString() : GetParentDirectory(entry.assetPath.ToString());
        bool isOpen = EditorUI.current.menus.ContextMenu(
            id,
            CreateDirectoryInteraction(creationDirectory),
            assets.edits.interactions.ForSelection(FileBrowserInteractionIDs.C_AREA, entry)
        );
        if (isOpen)
        {
            rename.MarkInteraction(presentation);
        }
    }

    internal void DrawDirectory(
        EditorContext context,
        string id,
        string relativePath,
        FileBrowserPresentation presentation
    ) {
        if (IsReadOnlySource(assets.edits.pipeline, relativePath))
        {
            return;
        }
        bool isOpen = EditorUI.current.menus.ContextMenu(id, CreateDirectoryInteraction(relativePath));
        if (isOpen)
        {
            rename.MarkInteraction(presentation);
        }
    }

    internal void DrawBackground(
        EditorContext context,
        string id,
        FileBrowserPresentation presentation
    ) {
        if (IsReadOnlyLocation(assets.edits.pipeline, assets.browser))
        {
            return;
        }
        bool isOpen = EditorUI.current.menus.WindowContextMenu(id, CreateDirectoryInteraction(assets.browser.currentDirectory));
        if (isOpen)
        {
            rename.MarkInteraction(presentation);
        }
    }

    private EditorInteraction CreateDirectoryInteraction(string relativePath)
        => assets.edits.interactions.For(FileBrowserInteractionIDs.C_AREA, NormalizePath(relativePath));
}
