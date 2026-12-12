using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaHierarchy
{
    private const double DRAG_DISTANCE = 4;
    private const string HIERARCHY_DROP_AREA = "Hierarchy";
    private const string DROP_INTO_CLASS = "drop-into";
    private const string DROP_BEFORE_CLASS = "drop-before";
    private const string DROP_AFTER_CLASS = "drop-after";
    private static readonly DataFormat<string> HIERARCHY_DRAG_FORMAT = DataFormat.CreateStringApplicationFormat("inno-hierarchy");
    private (PointerPressedEventArgs args, TreeViewItem row, Point origin, EditorObjectReference[] targets)? m_hierarchyPress;
    private (string token, RuntimeIdentity identity, EditorPlayModeState playState)? m_hierarchyDrag;
    private (TreeViewItem row, string style)? m_hierarchyDropTarget;
    private bool m_hierarchyDropQueued;

    /// <summary>
    /// Preserves a selected group while a plain press can start dragging it.
    /// </summary>
    /// <param name="selectable">
    /// The row Avalonia is considering for selection.
    /// </param>
    /// <param name="eventArgs">
    /// The pointer event offered to that row.
    /// </param>
    /// <returns>
    /// True when this pointer event should select the row.
    /// </returns>
    protected override bool ShouldTriggerSelection(
        Visual selectable,
        PointerEventArgs eventArgs
    ) {
        if (m_hierarchyPress is { } press
            && press.targets.Length > 1
            && ReferenceEquals(press.row, selectable)
            && ReferenceEquals(press.args.Pointer, eventArgs.Pointer)
        ) {
            return eventArgs is PointerReleasedEventArgs { InitialPressMouseButton: MouseButton.Left }
                   && new Rect(selectable.Bounds.Size).Contains(eventArgs.GetPosition(selectable));
        }
        return base.ShouldTriggerSelection(selectable, eventArgs);
    }

    private void BindHierarchyDragDrop()
    {
        AddHandler(PointerPressedEvent, OnHierarchyDragPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnHierarchyDragMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnHierarchyDragReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragEnterHandler(this, OnHierarchyDragOver);
        DragDrop.AddDragOverHandler(this, OnHierarchyDragOver);
        DragDrop.AddDragLeaveHandler(this, OnHierarchyDragLeave);
        DragDrop.AddDropHandler(this, OnHierarchyDrop);
    }

    private void OnHierarchyDragPressed(
        object? sender,
        PointerPressedEventArgs args
    ) {
        m_hierarchyPress = null;
        if (m_hierarchyDrag is not null
            || args.Pointer.Type != PointerType.Mouse
            || args.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed
            || args.KeyModifiers != KeyModifiers.None
            || args.Source is not Visual source
            || source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null
            || FindHierarchyRow(source) is not { } hit
            || hit.row.Tag is not SceneObjectSnapshot { kind: SceneObjectKind.Object, isEditable: true } snapshot
        ) {
            return;
        }

        TreeViewItem row = hit.row;
        SceneObjectSnapshot[] selection = SelectedItems.Contains(row)
                                          ? SelectedItems.OfType<TreeViewItem>().Select(item => (SceneObjectSnapshot)item.Tag!).ToArray()
                                          : [snapshot];
        if (selection.All(item => item.kind == SceneObjectKind.Object && item.isEditable))
        {
            m_hierarchyPress = (args, row, args.GetPosition(this), selection.Select(item => item.reference).ToArray());
        }
    }

    private async void OnHierarchyDragMoved(
        object? sender,
        PointerEventArgs args
    ) {
        if (m_hierarchyPress is not { } press || !ReferenceEquals(args.Pointer, press.args.Pointer))
        {
            return;
        }
        if (!args.Properties.IsLeftButtonPressed || !IsEnabled || TopLevel.GetTopLevel(press.row) is null)
        {
            m_hierarchyPress = null;
            return;
        }
        Vector current = args.GetPosition(this);
        Vector movement = current - (Vector)press.origin;
        if (movement.Length < DRAG_DISTANCE)
        {
            return;
        }

        args.Handled = true;
        m_hierarchyPress = null;
        if (press.row.Tag is not SceneObjectSnapshot snapshot
            || ResolveHierarchyDropTarget(snapshot.reference) is not { } source
        ) {
            return;
        }
        string token = Guid.NewGuid().ToString("N");
        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(HIERARCHY_DRAG_FORMAT, token));
        EditorInteraction gesture = m_interactions.For(HIERARCHY_DROP_AREA);
        try
        {
            RuntimeIdentity identity = gesture.BeginDrag(new EditorDragData(source, snapshot.name, press.targets));
            m_hierarchyDrag = (token, identity, playState);
            _ = await DragDrop.DoDragDropAsync(press.args, transfer, DragDropEffects.Move);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            m_reportStatus(error.Message);
        }
        finally
        {
            if (!m_hierarchyDropQueued && m_hierarchyDrag is { } drag)
            {
                gesture.EndDrag(drag.identity);
                m_hierarchyDrag = null;
            }
            SetHierarchyDropTarget(null);
        }
    }

    private void OnHierarchyDragReleased(
        object? sender,
        PointerReleasedEventArgs args
    ) {
        if (ReferenceEquals(m_hierarchyPress?.args.Pointer, args.Pointer))
        {
            m_hierarchyPress = null;
        }
    }

    private void OnHierarchyDragOver(
        object? sender,
        DragEventArgs args
    ) {
        if (m_hierarchyDrag is null)
        {
            return;
        }
        HierarchyDropHit? drop = QueryHierarchyDrop(args);
        args.DragEffects = drop is null ? DragDropEffects.None : DragDropEffects.Move;
        args.Handled = true;
        SetHierarchyDropTarget(drop?.target);
    }

    private void OnHierarchyDragLeave(
        object? sender,
        DragEventArgs args
    ) => SetHierarchyDropTarget(null);

    private void OnHierarchyDrop(
        object? sender,
        DragEventArgs args
    ) {
        if (m_hierarchyDrag is not { } drag)
        {
            return;
        }
        HierarchyDropHit? drop = QueryHierarchyDrop(args);
        args.DragEffects = drop is null ? DragDropEffects.None : DragDropEffects.Move;
        args.Handled = true;
        SetHierarchyDropTarget(null);
        if (drop is { } accepted)
        {
            m_hierarchyDropQueued = true;
            m_enqueue(() =>
            {
                EditorInteraction gesture = m_interactions.For(
                    HIERARCHY_DROP_AREA,
                    ResolveHierarchyDropTarget(accepted.destination.reference)
                );
                try
                {
                    if (IsEnabled && playState == drag.playState
                        && m_interactions.TryGetModule(out SceneQueries? queries)
                        && queries!.IsHierarchyCurrent(accepted.destination)
                    )
                    {
                        _ = gesture.Drop(drag.identity, accepted.placement);
                    }
                }
                finally
                {
                    gesture.EndDrag(drag.identity);
                    m_hierarchyDropQueued = false;
                    m_hierarchyDrag = null;
                }
            });
        }
    }

    private HierarchyDropHit? QueryHierarchyDrop(DragEventArgs args)
    {
        if (!IsEnabled
            || m_hierarchyDrag is not { } drag
            || playState != drag.playState
            || FindHierarchyRow(args.Source as Visual) is not { } hit
            || hit.row.Tag is not SceneObjectSnapshot { isEditable: true } destination
            || ResolveHierarchyDropTarget(destination.reference) is not { } target
            || args.DataTransfer.TryGetValue(HIERARCHY_DRAG_FORMAT) != drag.token
        ) {
            return null;
        }

        EditorDropPlacement placement = EditorDropPlacement.Into;
        if (destination.kind == SceneObjectKind.Object)
        {
            double y = args.GetPosition(hit.header).Y;
            double edge = hit.header.Bounds.Height / 4;
            if (y < edge || y > hit.header.Bounds.Height - edge)
            {
                placement = y < edge ? EditorDropPlacement.Before : EditorDropPlacement.After;
            }
        }
        EditorDropStatus status = m_interactions.For(HIERARCHY_DROP_AREA, target).QueryDrop(drag.identity, placement);
        string style = status.visual switch
        {
            EditorDropVisual.InsertBefore => DROP_BEFORE_CLASS,
            EditorDropVisual.InsertAfter => DROP_AFTER_CLASS,
            _ => DROP_INTO_CLASS
        };
        return status.canDrop ? new HierarchyDropHit(destination, placement, (hit.row, style)) : null;
    }

    private IdentityObject? ResolveHierarchyDropTarget(EditorObjectReference reference)
        => m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
           && target?.identity.persistentID == reference.persistentID ? target : null;

    private (TreeViewItem row, Border header)? FindHierarchyRow(Visual? source)
    {
        Border? row = source?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(border => border.Name == "PART_LayoutRoot");
        return row?.TemplatedParent is TreeViewItem { Tag: SceneObjectSnapshot snapshot } item
               && m_items.TryGetValue(snapshot.reference, out TreeViewItem? current)
               && ReferenceEquals(current, item)
               ? (item, row)
               : null;
    }

    private void SetHierarchyDropTarget((TreeViewItem row, string style)? target)
    {
        if (m_hierarchyDropTarget != target)
        {
            if (m_hierarchyDropTarget is { } previous)
            {
                previous.row.Classes.Remove(previous.style);
            }
            m_hierarchyDropTarget = target;
            if (target is { } next)
            {
                next.row.Classes.Add(next.style);
            }
        }
    }

    private readonly record struct HierarchyDropHit(
        SceneObjectSnapshot destination,
        EditorDropPlacement placement,
        (TreeViewItem row, string style) target
    );
}
