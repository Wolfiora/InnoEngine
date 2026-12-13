using System;
using System.Linq;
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
    private (PointerPressedEventArgs args, Point origin, EntryRow entry, EditorObjectReference[] moveTargets)? m_assetDragPress;
    private EntryRow? m_draggedAsset;
    private EditorObjectReference[] m_draggedMoveTargets = [];
    private Control? m_assetDropTarget;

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
        DragDrop.SetAllowDrop(m_entries, true);
        DragDrop.SetAllowDrop(m_folders, true);
        m_entries.AddHandler(DragDrop.DragOverEvent, OnAssetDragOver);
        m_folders.AddHandler(DragDrop.DragOverEvent, OnAssetDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnAssetDragLeave, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnAssetDrop);
    }

    private void OnAssetDragPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        m_assetDragPress = null;
        if (args.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed || args.KeyModifiers != KeyModifiers.None
            || args.Source is not Visual source || InlineEditableCaption.IsEditingSource(source)
        ) {
            return;
        }
        EntryRow? entry = (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as EntryRow)
                          ?? (source.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag as EntryRow);
        if (entry is { isDirectory: false } || entry is { isDirectory: true } && m_writableSources.Contains(entry.path.source))
        {
            bool inContents = source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null;
            m_assetDragPress = (args, args.GetPosition(this), entry, MoveTargets(entry, inContents));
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
        m_draggedMoveTargets = press.moveTargets;
        DragDropEffects effects = press.entry.isDirectory ? DragDropEffects.None : DragDropEffects.Copy;
        if (m_draggedMoveTargets.Length != 0)
        {
            effects |= DragDropEffects.Move;
        }
        args.Handled = true;
        try
        {
            if (!press.entry.isDirectory)
            {
                assetDragChanged?.Invoke(true);
            }
            _ = await DragDrop.DoDragDropAsync(press.args, data, effects);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            ToolTip.SetTip(this, error.Message);
        }
        finally
        {
            m_draggedAsset = null;
            m_draggedMoveTargets = [];
            SetAssetDropTarget(null);
            m_refreshEntries = true;
            if (!press.entry.isDirectory)
            {
                assetDragChanged?.Invoke(false);
            }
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
        if (press.entry.isDirectory)
        {
            if ((press.args.Source as Visual)?.FindAncestorOfType<TreeViewItem>() is not null)
            {
                Navigate(press.entry.path);
            }
            else
            {
                QueueEntrySelection(press.entry);
            }
        }
        else if (press.entry.child is not null)
        {
            SelectChild(press.entry);
        }
        else
        {
            Enqueue(new EditorActionRequest("editor/select", [press.entry.reference]));
        }
    }

    private EditorObjectReference[] MoveTargets(
        EntryRow entry,
        bool inContents
    ) {
        if (entry.child is not null || !m_writableSources.Contains(entry.path.source))
        {
            return [];
        }
        if (inContents && m_entries.SelectedItems?.Contains(entry) == true)
        {
            EntryRow[] rows = m_entries.SelectedItems.OfType<EntryRow>().ToArray();
            return rows.All(static row => row.child is null) ? rows.Select(static row => row.reference).ToArray() : [];
        }
        return [entry.reference];
    }

    private void OnAssetDragOver(
        object? sender,
        DragEventArgs args
    ) {
        if (m_draggedAsset is null)
        {
            return;
        }
        (EditorActionRequest? request, Control? target) = QueryAssetDrop(args);
        args.DragEffects = request is null ? DragDropEffects.None : DragDropEffects.Move;
        args.Handled = true;
        SetAssetDropTarget(target);
    }

    private void OnAssetDragLeave(
        object? sender,
        DragEventArgs args
    ) => SetAssetDropTarget(null);

    private void OnAssetDrop(
        object? sender,
        DragEventArgs args
    ) {
        if (m_draggedAsset is null)
        {
            return;
        }
        (EditorActionRequest? request, _) = QueryAssetDrop(args);
        args.Handled = true;
        args.DragEffects = request is null ? DragDropEffects.None : DragDropEffects.Move;
        SetAssetDropTarget(null);
        if (request is not null)
        {
            Enqueue(request);
        }
    }

    private (EditorActionRequest? request, Control? target) QueryAssetDrop(DragEventArgs args)
    {
        if (m_draggedAsset is not { } source || m_draggedMoveTargets.Length == 0
            || args.DataTransfer.TryGetValue(ASSET_DRAG_FORMAT) != DragIdentity(source)
            || args.Source is not Visual hit
        ) {
            return default;
        }

        Control? target = hit.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        AssetPath? destination = (target as TreeViewItem)?.Tag switch
        {
            EntryRow { isDirectory: true } folder => folder.path,
            AssetPath path => path,
            _ => null
        };
        if (target is null && hit.FindAncestorOfType<ListBox>(includeSelf: true) == m_entries)
        {
            ListBoxItem? item = hit.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            target = item is null ? m_entries : item;
            destination = item is null ? m_directory : (item.DataContext as EntryRow) is { isDirectory: true } folder ? folder.path : null;
        }
        if (destination is not { } directory || !m_writableSources.Contains(directory.source))
        {
            return default;
        }
        EditorActionRequest request = m_interactions.CreateRequest(AssetActionIDs.MOVE, directory.ToString(), m_draggedMoveTargets);
        return m_interactions.Query(request).canExecute ? (request, target) : default;
    }

    private void SetAssetDropTarget(Control? target)
    {
        if (m_assetDropTarget != target)
        {
            m_assetDropTarget?.Classes.Remove("asset-drop-into");
            target?.Classes.Add("asset-drop-into");
            m_assetDropTarget = target;
        }
    }

    private static string DragIdentity(EntryRow entry)
        => entry.child is { } child ? child.persistentID.ToString("D") : entry.reference.runtimeIdentity.ToString();
}
