using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser
{
    private static readonly DataFormat<string> ASSET_DRAG_FORMAT = DataFormat.CreateStringApplicationFormat("inno-asset-reference");
    private (PointerPressedEventArgs args, Point origin, EntryRow entry)? m_assetDragPress;
    private EntryRow? m_draggedAsset;

    internal event Action<bool>? assetDragChanged;

    internal Guid? ResolveDraggedAsset(DragEventArgs args)
    {
        if (m_draggedAsset is not { } entry || args.DataTransfer.TryGetValue(ASSET_DRAG_FORMAT) != DragIdentity(entry)
            || !m_interactions.TryResolveIdentity(entry.reference.runtimeIdentity, out var target)
            || target is not AssetFileEntry { isDirectory: false } file || file.identity.persistentID != entry.reference.persistentID
            || !TryGetChildPipeline(out AssetPipeline pipeline)
            || !pipeline.TryGetPersistentID(file.assetPath, out Guid parentID)
        ) {
            return null;
        }
        if (entry.child is not { } child)
        {
            return parentID;
        }
        if (child.parentID == parentID && pipeline.TryGetAssetType(child.persistentID, out _)
        ) {
            return child.persistentID;
        }
        return null;
    }

    private void BindAssetDrag()
    {
        m_entries.AddHandler(PointerPressedEvent, OnAssetDragPressed, RoutingStrategies.Tunnel);
        m_folders.AddHandler(PointerPressedEvent, OnAssetDragPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnAssetDragMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnAssetDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnAssetDragPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        m_assetDragPress = null;
        if (args.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed || args.KeyModifiers != KeyModifiers.None
            || args.Source is not Visual source
        ) {
            return;
        }
        EntryRow? entry = (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as EntryRow)
                          ?? (source.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag as EntryRow);
        if (entry is { isDirectory: false })
        {
            m_assetDragPress = (args, args.GetPosition(this), entry);
        }
    }

    private async void OnAssetDragMoved(
        object? sender,
        PointerEventArgs args
    ) {
        if (m_assetDragPress is not { } press || args.Pointer != press.args.Pointer)
        {
            return;
        }
        if (!args.Properties.IsLeftButtonPressed)
        {
            m_assetDragPress = null;
            return;
        }
        Point delta = args.GetPosition(this) - press.origin;
        if (new Vector(delta.X, delta.Y).Length < 4)
        {
            return;
        }
        m_assetDragPress = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ASSET_DRAG_FORMAT, DragIdentity(press.entry)));
        m_draggedAsset = press.entry;
        args.Handled = true;
        try
        {
            assetDragChanged?.Invoke(true);
            _ = await DragDrop.DoDragDropAsync(press.args, data, DragDropEffects.Copy);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            ToolTip.SetTip(this, error.Message);
        }
        finally
        {
            m_draggedAsset = null;
            m_refreshEntries = true;
            assetDragChanged?.Invoke(false);
        }
    }

    private void OnAssetDragReleased(
        object? sender,
        PointerReleasedEventArgs args
    ) {
        if (m_assetDragPress is not { } press || args.Pointer != press.args.Pointer)
        {
            return;
        }
        m_assetDragPress = null;
        if (press.entry.child is not null)
        {
            SelectChild(press.entry);
        }
        else
        {
            Enqueue(new EditorActionRequest("editor/select", [press.entry.reference]));
        }
    }

    private static string DragIdentity(EntryRow entry)
        => entry.child is { } child ? child.persistentID.ToString("D") : entry.reference.runtimeIdentity.ToString();
}
