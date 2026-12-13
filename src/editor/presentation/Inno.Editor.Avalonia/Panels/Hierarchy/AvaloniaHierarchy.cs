using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Inno.Core.Identity;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaHierarchy : TreeView
{
    internal const string SELECT = "editor/select";
    internal const string CLEAR_SELECTION = "editor/clear-selection";
    private readonly AvaloniaPanelQuery m_panelQuery = new();
    private readonly EditorIcons m_icons = new();
    private readonly AvaloniaRenameGesture m_rename = new();

    private readonly IEditorInteractionHost m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorActionRequest, bool> m_execute;
    private readonly Action<string?> m_reportStatus;
    private readonly AvaloniaItemActions m_itemActions;
    private readonly Dictionary<EditorObjectReference, TreeViewItem> m_items = [];
    private readonly List<(Guid typeID, TextBlock label)> m_typeIcons = [];
    private bool m_syncingSelection;

    internal AvaloniaHierarchy(
        IEditorInteractionHost interactions,
        Action<Action> enqueue,
        Action<EditorActionRequest, bool> execute,
        Action<string?> reportStatus
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_execute = execute;
        m_reportStatus = reportStatus;
        m_itemActions = new AvaloniaItemActions(interactions, request => enqueue(() => execute(request, false)));
        Classes.Add("hierarchy");
        Margin = new Thickness(0, 0, 0, 4);
        SelectionMode = SelectionMode.Multiple;
        SelectionChanged += OnHierarchySelectionChanged;
        ContextRequested += OnHierarchyContextRequested;
        m_itemActions.Bind(this, () => ItemActions(SelectedItem as TreeViewItem), () => SelectedItem as TreeViewItem);
        BindHierarchyDragDrop();
    }

    /// <summary>
    /// Publishes the complete TreeView selection after the native input gesture finishes.
    /// </summary>
    /// <param name="container">
    /// The item that received input.
    /// </param>
    /// <param name="eventArgs">
    /// The pointer or key event offered to the native tree.
    /// </param>
    /// <returns>
    /// True when the TreeView handled the input.
    /// </returns>
    public override bool UpdateSelectionFromEvent(
        Control container,
        RoutedEventArgs eventArgs
    ) {
        bool syncing = m_syncingSelection;
        m_syncingSelection = true;
        bool handled;
        try
        {
            handled = base.UpdateSelectionFromEvent(container, eventArgs);
        }
        finally
        {
            m_syncingSelection = syncing;
        }
        if (handled && !syncing)
        {
            QueueSelection((container as TreeViewItem)?.Tag as SceneObjectSnapshot);
        }
        return handled;
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(TreeView);

    internal EditorPlayModeState playState { get; set; }

    internal SceneObjectSnapshot? FindSceneSelection(EditorObjectReference reference)
        => m_items.GetValueOrDefault(reference)?.Tag as SceneObjectSnapshot;

    internal SceneObjectSnapshot[] SyncSelection()
    {
        EditorSelectionSnapshot selection = m_interactions.GetSelection();
        TreeViewItem[] items = selection.references
            .Select(reference => m_items.GetValueOrDefault(reference))
            .OfType<TreeViewItem>()
            .ToArray();
        TreeViewItem? anchor = items.FirstOrDefault(
            item => ((SceneObjectSnapshot)item.Tag!).reference.runtimeIdentity == selection.anchor
        );
        m_syncingSelection = true;
        try
        {
            if (SelectedItems.Count != items.Length
                || items.Any(item => !SelectedItems.Contains(item))
                || (anchor is not null && SelectedItem != anchor)
            ) {
                SelectedItem = anchor;
                foreach (TreeViewItem item in items)
                {
                    if (item != anchor)
                    {
                        SelectedItems.Add(item);
                    }
                }
            }
        }
        finally
        {
            m_syncingSelection = false;
        }
        return items.Length == selection.references.Count
               ? items.Select(item => (SceneObjectSnapshot)item.Tag!).ToArray()
               : [];
    }

    internal void Refresh()
    {
        m_hierarchyPress = null;
        SetHierarchyDropTarget(null);
        m_syncingSelection = true;
        try
        {
            var collapsed = new HashSet<EditorObjectReference>();
            foreach ((EditorObjectReference reference, TreeViewItem item) in m_items)
            {
                if (!item.IsExpanded)
                {
                    collapsed.Add(reference);
                }
            }
            m_items.Clear();
            m_typeIcons.Clear();
            Items.Clear();
            _ = m_interactions.TryGetModule(out EditorTypeIcons? icons);
            List<SceneObjectSnapshot> scenes = m_panelQuery.Capture<SceneObjectSnapshot>(
                m_interactions,
                m_reportStatus,
                "scene/scenes"
            );
            foreach (SceneObjectSnapshot scene in scenes)
            {
                TreeViewItem sceneItem = AddItem(scene, icons);
                Items.Add(sceneItem);
                List<SceneObjectSnapshot> objects = m_panelQuery.Capture<SceneObjectSnapshot>(
                    m_interactions,
                    m_reportStatus,
                    "scene/objects",
                    [scene.reference]
                );
                foreach (SceneObjectSnapshot obj in objects)
                {
                    _ = AddItem(obj, icons);
                }
            }
            foreach (TreeViewItem item in m_items.Values.OrderBy(item => ((SceneObjectSnapshot)item.Tag!).siblingIndex))
            {
                SceneObjectSnapshot snapshot = (SceneObjectSnapshot)item.Tag!;
                item.IsExpanded = !collapsed.Contains(snapshot.reference);
                if (snapshot.kind == SceneObjectKind.Scene)
                {
                    continue;
                }
                TreeViewItem parent = snapshot.parent is { } reference && m_items.TryGetValue(reference, out TreeViewItem? found)
                                      ? found
                                      : m_items[snapshot.scene];
                parent.Items.Add(item);
            }
        }
        finally
        {
            m_syncingSelection = false;
        }
    }

    internal void RefreshIcons(EditorTypeIcons icons)
    {
        foreach ((Guid typeID, TextBlock label) in m_typeIcons)
        {
            m_icons.SetGlyph(label, icons.GetTypeIcon(typeID, IconIDs.OBJECT));
        }
    }

    private TreeViewItem AddItem(
        SceneObjectSnapshot snapshot,
        EditorTypeIcons? icons
    ) {
        bool isScene = snapshot.kind == SceneObjectKind.Scene;
        EditorIcon icon = icons?.GetTypeIcon(snapshot.typeID, IconIDs.OBJECT) ?? m_icons.Resolve(IconIDs.OBJECT);
        Grid header = m_icons.Label(icon, snapshot.name, out TextBlock glyph, out TextBlock caption);
        m_typeIcons.Add((snapshot.typeID, glyph));
        var item = new TreeViewItem { Header = header, Tag = snapshot, IsExpanded = true };
        m_itemActions.BindRename(
            m_rename.ReplaceLabel(header, caption),
            () => ReferenceEquals(SelectedItem, item) ? ItemActions(item) : default
        );
        if (isScene)
        {
            item.Classes.Add("scene-row");
        }
        AutomationProperties.SetName(item, snapshot.name);
        m_items.Add(snapshot.reference, item);
        return item;
    }

    private void OnHierarchySelectionChanged(
        object? sender,
        SelectionChangedEventArgs args
    ) {
        if (!m_syncingSelection && ReferenceEquals(args.Source, this))
        {
            QueueSelection(null);
        }
    }

    private void QueueSelection(SceneObjectSnapshot? endpoint)
    {
        EditorObjectReference[] selected = SelectedItems.OfType<TreeViewItem>()
            .Select(item => ((SceneObjectSnapshot)item.Tag!).reference)
            .ToArray();
        EditorObjectReference? anchor = ((SelectedItem as TreeViewItem)?.Tag as SceneObjectSnapshot)?.reference;
        EditorObjectReference? primary = endpoint?.reference;
        EditorPlayModeState queuedState = playState;
        m_enqueue(() =>
        {
            if (!IsEnabled || playState != queuedState)
            {
                return;
            }
            if (selected.Length <= 1)
            {
                if (selected.Length == 0)
                {
                    m_execute(new EditorActionRequest(CLEAR_SELECTION), false);
                }
                else if (m_items.ContainsKey(selected[0]))
                {
                    m_execute(new EditorActionRequest(SELECT, selected), false);
                }
                return;
            }

            var targets = new List<IdentityObject>(selected.Length);
            IdentityObject? anchorTarget = null;
            IdentityObject? primaryTarget = null;
            foreach (EditorObjectReference reference in selected)
            {
                if (!m_items.ContainsKey(reference)
                    || !m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
                    || target?.identity.persistentID != reference.persistentID
                ) {
                    return;
                }
                targets.Add(target);
                if (reference == anchor)
                {
                    anchorTarget = target;
                }
                if (reference == primary)
                {
                    primaryTarget = target;
                }
            }
            if (primaryTarget is not null)
            {
                _ = targets.Remove(primaryTarget);
                targets.Add(primaryTarget);
            }
            m_interactions.SetSelection(targets, anchorTarget);
        });
    }

    private void OnHierarchyContextRequested(
        object? sender,
        ContextRequestedEventArgs args
    ) {
        TreeViewItem? item = (args.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        bool pointer = args.TryGetPosition(this, out _);
        item ??= pointer ? null : SelectedItem as TreeViewItem;
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        AddCreation("New Scene", new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        AddCreation(
            "Create Object",
            new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, item?.Tag is SceneObjectSnapshot target ? [target.scene] : null)
        );
        AvaloniaItemActions.Selection actions = ItemActions(item);
        if (item is not null && (actions.rename is not null || actions.delete is not null))
        {
            menu.Items.Add(new Separator());
            m_itemActions.AddMenu(menu, item, actions);
        }
        args.Handled = true;
        menu.Open(pointer || item is null ? this : item);

        void AddCreation(
            string label,
            EditorActionRequest request
        ) {
            var entry = new MenuItem { Header = label, IsEnabled = m_interactions.Query(request).canExecute };
            entry.Click += (
                _,
                _
            ) => m_enqueue(() => m_execute(request, true));
            menu.Items.Add(entry);
        }
    }

    private AvaloniaItemActions.Selection ItemActions(TreeViewItem? item)
    {
        if (item?.Tag is not SceneObjectSnapshot { isEditable: true } target)
        {
            return default;
        }
        SceneObjectSnapshot[] selected = SelectedItems.Contains(item)
                                         ? SelectedItems.OfType<TreeViewItem>()
                                             .Select(static row => row.Tag)
                                             .OfType<SceneObjectSnapshot>()
                                             .ToArray()
                                         : [target];
        EditorObjectReference[] references = selected.Select(static row => row.reference).ToArray();
        EditorActionRequest? delete = selected.All(static row => row.kind == SceneObjectKind.Object && row.isEditable)
                                      ? new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, references)
                                      : null;
        return new AvaloniaItemActions.Selection(
            target.name,
            selected.Length == 1 ? value => m_interactions.CreateRequest(SceneActionIDs.RENAME, value, [target.reference]) : null,
            delete
        );
    }
}
