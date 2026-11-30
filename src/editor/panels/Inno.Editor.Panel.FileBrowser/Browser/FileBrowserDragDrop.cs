using System;
using System.Numerics;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.FileBrowser;

/// <summary>
/// Binds managed File Browser drag sessions to native entry and directory items.
/// </summary>
/// <param name="assets">
/// The assets used to initialize this instance.
/// </param>
internal sealed class FileBrowserDragDrop(AssetBrowserModule assets)
{
    /// <summary>
    /// Publishes the supplied source entry as a managed File Browser drag payload.
    /// </summary>
    /// <param name="context">
    /// The current Editor context.
    /// </param>
    /// <param name="entry">
    /// The source entry bound to the last native item.
    /// </param>
    internal void DrawAssetSource(
        EditorContext context,
        AssetFileEntry entry
    ) {
        if (!assets.edits.TryCreateContext(entry.assetPath.ToString(), out AssetEditorContext? assetContext)
            || assetContext is null
            || !assets.edits.TryCreateDragData(assetContext, out EditorDragData? data)
            || data is null
        ) {
            return;
        }
        _ = EditorDragDropRenderer.Source(
            assets.edits.interactions.For(FileBrowserInteractionIDs.C_AREA, entry),
            data,
            () => Gui.Text(data.label)
        );
    }

    /// <summary>
    /// Accepts compatible File Browser payloads into a directory bound to the last native item.
    /// </summary>
    /// <param name="context">
    /// The current Editor context.
    /// </param>
    /// <param name="relativePath">
    /// The explicit target directory, or an empty string for the Assets root.
    /// </param>
    internal void DrawDirectoryTarget(
        EditorContext context,
        string relativePath
    ) {
        if (FileBrowserUtility.IsReadOnlySource(assets.edits.pipeline, relativePath))
        {
            return;
        }
        Vector2 minimum = Gui.GetItemMinimum();
        Vector2 maximum = Gui.GetItemMaximum();
        EditorDropWidgetResult result = EditorDragDropRenderer.Target(
            assets.edits.interactions.For(FileBrowserInteractionIDs.C_AREA, relativePath)
        );
        if (!result.isPreviewing || !result.status.canDrop)
        {
            return;
        }
        EditorUI.current.widgets.DropTargetHighlight(minimum, maximum);
    }

    /// <summary>
    /// Binds a writable file entry as a drop target so declared handlers can replace its content.
    /// </summary>
    /// <param name="entry">
    /// The file entry bound to the last native item.
    /// </param>
    internal void DrawFileTarget(AssetFileEntry entry)
    {
        if (entry.isDirectory || entry.isReadOnly)
        {
            return;
        }
        Vector2 minimum = Gui.GetItemMinimum();
        Vector2 maximum = Gui.GetItemMaximum();
        EditorDropWidgetResult result = EditorDragDropRenderer.Target(
            assets.edits.interactions.For(FileBrowserInteractionIDs.C_AREA, entry)
        );
        if (!result.isPreviewing || !result.status.canDrop)
        {
            return;
        }
        EditorUI.current.widgets.DropTargetHighlight(minimum, maximum);
    }
}
