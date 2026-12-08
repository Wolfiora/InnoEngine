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
    private EditorObjectReference? m_draggedAsset;

    internal event Action<bool>? assetDragChanged;

    internal AssetPath? ResolveDraggedAsset(DragEventArgs args)
        => m_draggedAsset is { } reference && args.DataTransfer.TryGetValue(ASSET_DRAG_FORMAT) == reference.runtimeIdentity.ToString()
           && m_interactions.TryResolveIdentity(reference.runtimeIdentity, out var target)
           && target is AssetFileEntry { isDirectory: false } file && file.identity.persistentID == reference.persistentID
           ? file.assetPath
           : null;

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
        EditorObjectReference reference = press.entry.reference;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ASSET_DRAG_FORMAT, reference.runtimeIdentity.ToString()));
        m_draggedAsset = reference;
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
        Enqueue(new EditorActionRequest("editor/select", [press.entry.reference]));
    }
}
