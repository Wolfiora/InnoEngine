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

    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaPanelQuery m_panelQuery;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorActionRequest, bool> m_execute;
    private readonly Action<string?> m_reportStatus;
    private readonly AvaloniaItemActions m_itemActions;
    private readonly Dictionary<EditorObjectReference, TreeViewItem> m_items = [];
    private readonly Dictionary<TreeViewItem, (TextBlock glyph, TextBlock caption)> m_labels = [];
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
        m_panelQuery = new AvaloniaPanelQuery(interactions, reportStatus);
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
        bool canRecycle = playState == EditorPlayModeState.Playing && !IsKeyboardFocusWithin && !IsPointerOver
                          && m_hierarchyPress is null && m_hierarchyDrag is null && !m_hierarchyDropQueued;
        m_hierarchyPress = null;
        SetHierarchyDropTarget(null);
        m_syncingSelection = true;
        try
        {
            List<SceneObjectSnapshot> scenes = m_panelQuery.Capture<SceneObjectSnapshot>("scene/scenes");
            var snapshots = new Dictionary<EditorObjectReference, SceneObjectSnapshot>();
            foreach (SceneObjectSnapshot scene in scenes)
            {
                snapshots.Add(scene.reference, scene);
                foreach (SceneObjectSnapshot obj in m_panelQuery.Capture<SceneObjectSnapshot>("scene/objects", [scene.reference]))
                {
                    snapshots.Add(obj.reference, obj);
                }
            }

            var replacements = new Dictionary<EditorObjectReference, TreeViewItem>();
            var retained = new HashSet<TreeViewItem>();
            if (canRecycle)
            {
                FindReplacements(snapshots, replacements, retained);
            }

            // Disconnect old parent links first, including moves out of a removed subtree.
            // An unchanged row keeps its visual tree, focus, expansion and rename gesture.
            foreach ((EditorObjectReference reference, TreeViewItem item) in m_items)
            {
                SceneObjectSnapshot previous = (SceneObjectSnapshot)item.Tag!;
                if (retained.Contains(item))
                {
                    continue;
                }
                if (snapshots.TryGetValue(reference, out SceneObjectSnapshot? next)
                    && previous.parent == next.parent && previous.scene == next.scene
                ) {
                    continue;
                }
                if (previous.kind == SceneObjectKind.Scene)
                {
                    Items.Remove(item);
                }
                else if (m_items.TryGetValue(previous.parent ?? previous.scene, out TreeViewItem? owner))
                {
                    owner.Items.Remove(item);
                }
            }
            foreach (EditorObjectReference reference in m_items.Keys.Where(key => !snapshots.ContainsKey(key)).ToArray())
            {
                TreeViewItem item = m_items[reference];
                if (!retained.Contains(item))
                {
                    m_labels.Remove(item);
                }
                m_items.Remove(reference);
            }
            foreach ((EditorObjectReference reference, TreeViewItem item) in replacements)
            {
                item.IsExpanded = true;
                m_items.Add(reference, item);
            }

            _ = m_interactions.TryGetModule(out EditorTypeIcons? icons);
            foreach (SceneObjectSnapshot snapshot in snapshots.Values)
            {
                UpdateItem(snapshot, icons);
            }
            for (int index = 0; index < scenes.Count; index++)
            {
                Place(this, index, m_items[scenes[index].reference]);
            }
            var positions = new Dictionary<TreeViewItem, int>();
            foreach (SceneObjectSnapshot snapshot in snapshots.Values.OrderBy(row => row.siblingIndex))
            {
                if (snapshot.kind == SceneObjectKind.Scene)
                {
                    continue;
                }
                TreeViewItem parent = snapshot.parent is { } reference && m_items.TryGetValue(reference, out TreeViewItem? found)
                                      ? found
                                      : m_items[snapshot.scene];
                int index = positions.GetValueOrDefault(parent);
                Place(parent, index, m_items[snapshot.reference]);
                positions[parent] = index + 1;
            }
        }
        finally
        {
            m_syncingSelection = false;
        }
    }

    internal void RefreshIcons(EditorTypeIcons icons)
    {
        foreach ((TreeViewItem item, var labels) in m_labels)
        {
            Guid typeID = ((SceneObjectSnapshot)item.Tag!).typeID;
            EditorIcon.SetGlyph(labels.glyph, icons.GetTypeIcon(typeID, IconIDs.OBJECT));
        }
    }

    private void FindReplacements(
        Dictionary<EditorObjectReference, SceneObjectSnapshot> snapshots,
        Dictionary<EditorObjectReference, TreeViewItem> replacements,
        HashSet<TreeViewItem> retained
    ) {
        // A running world can replace entire subtrees in one tick. Keep the visual at the
        // same position only when its old object disappeared and nobody is interacting with it.
        foreach (SceneObjectSnapshot next in snapshots.Values)
        {
            EditorObjectReference parent = next.parent ?? next.scene;
            if (next.siblingIndex is not int index || index < 0 || m_items.ContainsKey(next.reference))
            {
                continue;
            }
            TreeViewItem? owner = replacements.GetValueOrDefault(parent) ?? m_items.GetValueOrDefault(parent);
            if (owner is null
                || index >= owner.Items.Count
                || owner.Items[index] is not TreeViewItem { IsSelected: false, Tag: SceneObjectSnapshot old } row
                || old.scene != next.scene || old.kind != next.kind || snapshots.ContainsKey(old.reference)
            ) {
                continue;
            }
            if (retained.Add(row))
            {
                replacements.Add(next.reference, row);
            }
        }
    }

    private void UpdateItem(
        SceneObjectSnapshot snapshot,
        EditorTypeIcons? icons
    ) {
        if (m_items.TryGetValue(snapshot.reference, out TreeViewItem? existing))
        {
            SceneObjectSnapshot previous = (SceneObjectSnapshot)existing.Tag!;
            existing.Tag = snapshot;
            if (previous.name != snapshot.name)
            {
                m_labels[existing].caption.Text = snapshot.name;
                AutomationProperties.SetName(existing, snapshot.name);
            }
            if (previous.typeID != snapshot.typeID)
            {
                EditorIcon.SetGlyph(m_labels[existing].glyph, ResolveIcon());
            }
            return;
        }

        EditorIcon ResolveIcon()
            => icons?.GetTypeIcon(snapshot.typeID, IconIDs.OBJECT) ?? EditorIcon.Resolve(IconIDs.OBJECT);

        bool isScene = snapshot.kind == SceneObjectKind.Scene;
        Grid header = EditorIcon.Label(ResolveIcon(), snapshot.name, out TextBlock glyph, out TextBlock caption);
        var item = new TreeViewItem { Header = header, Tag = snapshot, IsExpanded = true };
        m_itemActions.BindRename(
            InlineEditableCaption.ReplaceLabel(header, caption),
            () => ReferenceEquals(SelectedItem, item) ? ItemActions(item) : default
        );
        if (isScene)
        {
            item.Classes.Add("scene-row");
        }
        AutomationProperties.SetName(item, snapshot.name);
        m_items.Add(snapshot.reference, item);
        m_labels.Add(item, (glyph, caption));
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

            if (selected.Any(reference => !m_items.ContainsKey(reference)))
            {
                return;
            }
            if (primary is { } target && Array.IndexOf(selected, target) is int index && index >= 0)
            {
                Array.Copy(selected, index + 1, selected, index, selected.Length - index - 1);
                selected[^1] = target;
            }
            _ = m_interactions.TrySetSelection(selected, anchor);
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
        if (item?.Tag is SceneObjectSnapshot { kind: SceneObjectKind.Scene or SceneObjectKind.Object } destination)
        {
            AddCreation(
                destination.kind == SceneObjectKind.Scene ? "Create Object" : "Create Child Object",
                new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [destination.reference])
            );
        }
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

    private static void Place(
        ItemsControl parent,
        int index,
        TreeViewItem item
    ) {
        if (index < parent.Items.Count && ReferenceEquals(parent.Items[index], item))
        {
            return;
        }
        parent.Items.Remove(item);
        parent.Items.Insert(index, item);
    }
}
