using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaHierarchy : ListBox
{
    internal const string SELECT = "editor/select";
    internal const string CLEAR_SELECTION = "editor/clear-selection";

    private readonly IEditorInteractionHost m_interactions;
    private readonly AvaloniaPanelQuery m_panelQuery;
    private readonly Action<Action> m_enqueue;
    private readonly Action<Action> m_enqueueSelection;
    private readonly Action<EditorActionRequest, bool> m_execute;
    private readonly Action<string?> m_reportStatus;
    private readonly AvaloniaItemActions m_itemActions;
    private readonly Dictionary<EditorObjectReference, Node> m_items = [];
    private readonly List<Node> m_roots = [];
    private readonly AvaloniaList<Node> m_rows = [];
    private ulong? m_projectionVersion;
    private SceneQueries? m_queries;
    private EditorTypeIcons? m_icons;
    private bool m_syncingSelection;

    internal AvaloniaHierarchy(
        IEditorInteractionHost interactions,
        Action<Action> enqueue,
        Action<Action> enqueueSelection,
        Action<EditorActionRequest, bool> execute,
        Action<string?> reportStatus
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_enqueueSelection = enqueueSelection;
        m_execute = execute;
        m_reportStatus = reportStatus;
        m_panelQuery = new AvaloniaPanelQuery(interactions, reportStatus);
        m_itemActions = new AvaloniaItemActions(interactions, request => enqueue(() => execute(request, false)));
        Classes.Add("hierarchy");
        Margin = new Thickness(0, 0, 0, 4);
        SelectionMode = SelectionMode.Multiple;
        ItemsSource = m_rows;
        SelectionChanged += OnHierarchySelectionChanged;
        ContextRequested += OnHierarchyContextRequested;
        m_itemActions.Bind(this, () => ItemActions(SelectedItem as Node), () => ContainerFromIndex(SelectedIndex));
        BindHierarchyDragDrop();
    }

    /// <summary>
    /// Publishes the complete ListBox selection after the native input gesture finishes.
    /// </summary>
    /// <param name="container">
    /// The item that received input.
    /// </param>
    /// <param name="eventArgs">
    /// The pointer or key event offered to the native tree.
    /// </param>
    /// <returns>
    /// True when the ListBox handled the input.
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
            QueueSelection((container.DataContext as Node)?.snapshot);
        }
        return handled;
    }

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(ListBox);

    internal EditorPlayModeState playState { get; set; }

    /// <inheritdoc/>
    protected override Control CreateContainerForItemOverride(
        object? item,
        int index,
        object? recycleKey
    ) => new Row(this);

    /// <inheritdoc/>
    protected override void PrepareContainerForItemOverride(
        Control element,
        object? item,
        int index
    ) {
        base.PrepareContainerForItemOverride(element, item, index);
        ((Row)element).Bind((Node)item!, m_icons);
    }

    /// <inheritdoc/>
    protected override void ClearContainerForItemOverride(Control element)
    {
        if (ReferenceEquals(m_hierarchyPress?.row, element))
        {
            m_hierarchyPress = null;
        }
        if (ReferenceEquals(m_hierarchyDropTarget?.row, element))
        {
            SetHierarchyDropTarget(null);
        }
        base.ClearContainerForItemOverride(element);
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.KeyModifiers == KeyModifiers.None && e.Key is Key.Left or Key.Right
            && SelectedItem is Node node && !InlineEditableCaption.IsEditingSource(e.Source)
        ) {
            bool expand = e.Key == Key.Right;
            if (node.hasChildren && node.expanded != expand)
            {
                Toggle(node);
            }
            else if ((expand ? node.children?.FirstOrDefault() : node.parent) is { } next)
            {
                SelectedIndex = next.index;
                ScrollIntoView(next.index);
            }
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        // A plain press below the rows targets no object, so it clears the selection.
        if (e.Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && e.KeyModifiers == KeyModifiers.None
            && e.Source is Visual source
            && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is null
            && source.FindAncestorOfType<ScrollBar>(includeSelf: true) is null
            && m_interactions.GetSelection().references.Count != 0
        ) {
            if (SelectedItems!.Count != 0)
            {
                SelectedItems.Clear();
            }
            else
            {
                // Selected objects under a collapsed parent have no rows, so the list reports no change.
                QueueSelection(null);
            }
        }
    }

    internal void SyncSelection()
    {
        EditorSelectionSnapshot selection = m_interactions.GetSelection();
        Node[] items = selection.references.Select(reference => m_items.GetValueOrDefault(reference)).OfType<Node>().ToArray();
        Node? anchor = items.FirstOrDefault(item => item.snapshot.reference.runtimeIdentity == selection.anchor);
        m_syncingSelection = true;
        try
        {
            Node[] visible = items.Where(item => item.index >= 0).ToArray();
            if (SelectedItems!.Count != visible.Length || visible.Any(item => !SelectedItems.Contains(item))
                || anchor is { index: >= 0 } && SelectedItem != anchor
            ) {
                SelectedItems.Clear();
                if (anchor is { index: >= 0 })
                {
                    SelectedItem = anchor;
                }
                foreach (Node item in visible)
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
    }

    internal void Refresh()
    {
        m_hierarchyPress = null;
        SetHierarchyDropTarget(null);
        _ = m_interactions.TryGetModule(out m_icons);
        _ = m_interactions.TryGetModule(out m_queries);
        ulong? previous = m_projectionVersion;
        m_projectionVersion = m_queries?.playHierarchyVersion;
        if (previous.HasValue && m_projectionVersion.HasValue)
        {
            if (previous == m_projectionVersion)
            {
                RefreshVisibleRows();
                return;
            }
            if (m_queries!.ReadHierarchyChanges(previous.Value) is { } update
                && update.version == m_projectionVersion && ApplyHierarchyChange(update)
            ) {
                return;
            }
        }
        List<SceneObjectSnapshot> scenes = m_panelQuery.Capture<SceneObjectSnapshot>("scene/scenes");
        var current = new HashSet<EditorObjectReference>();
        m_roots.Clear();
        foreach (SceneObjectSnapshot scene in scenes)
        {
            Node root = Update(scene);
            m_roots.Add(root);
            List<SceneObjectSnapshot> objects = m_panelQuery.Capture<SceneObjectSnapshot>("scene/objects", [scene.reference]);
            foreach (SceneObjectSnapshot item in objects)
            {
                Update(item);
            }
            foreach (SceneObjectSnapshot item in objects.OrderBy(item => item.siblingIndex))
            {
                Node child = m_items[item.reference];
                Node parent = item.parent is { } reference && current.Contains(reference) ? m_items[reference] : root;
                child.parent = parent;
                (parent.children ??= []).Add(child);
            }
        }
        foreach (EditorObjectReference reference in m_items.Keys.Where(key => !current.Contains(key)).ToArray())
        {
            m_items.Remove(reference);
        }
        PublishRows();

        Node Update(SceneObjectSnapshot snapshot)
        {
            current.Add(snapshot.reference);
            if (!m_items.TryGetValue(snapshot.reference, out Node? node))
            {
                node = new Node(snapshot);
                m_items.Add(snapshot.reference, node);
            }
            node.snapshot = snapshot;
            node.children?.Clear();
            node.parent = null;
            node.index = -1;
            return node;
        }
    }

    internal void RefreshIcons(EditorTypeIcons icons)
    {
        m_icons = icons;
        RefreshVisibleRows();
    }

    private bool ApplyHierarchyChange(SceneHierarchyChange change)
    {
        IEnumerable<EditorObjectReference> scenes = change.changed
            .Where(item => item.kind == SceneObjectKind.Scene)
            .Select(item => item.reference);
        if (!scenes.SequenceEqual(m_roots.Select(root => root.snapshot.reference)))
        {
            return false;
        }
        var affected = new HashSet<Node>();
        foreach (EditorObjectReference reference in change.removed)
        {
            if (m_items.Remove(reference, out Node? node) && node.parent is { } parent)
            {
                affected.Add(parent);
            }
        }
        List<Node> moved = [];
        foreach (SceneObjectSnapshot item in change.changed)
        {
            if (!m_items.TryGetValue(item.reference, out Node? node))
            {
                node = new Node(item);
                m_items.Add(item.reference, node);
                moved.Add(node);
            }
            else if (item.parent != node.snapshot.parent || item.siblingIndex != node.snapshot.siblingIndex)
            {
                if (node.parent is { } parent)
                {
                    affected.Add(parent);
                }
                moved.Add(node);
            }
            node.snapshot = item;
        }
        if (moved.Count == 0 && affected.Count == 0)
        {
            RefreshVisibleRows();
            return true;
        }
        foreach (Node node in moved)
        {
            if (node.snapshot.parent is not { } address || !m_items.TryGetValue(address, out Node? parent))
            {
                return false;
            }
            node.previousParent = node.parent;
            node.parent = parent;
            affected.Add(parent);
        }
        foreach (Node parent in affected)
        {
            parent.children?.RemoveAll(child => child.parent != parent || !m_items.ContainsKey(child.snapshot.reference));
        }
        foreach (Node node in moved)
        {
            if (node.parent is { } parent && node.previousParent != parent)
            {
                (parent.children ??= []).Add(node);
            }
            node.previousParent = null;
        }
        foreach (Node parent in affected)
        {
            parent.children?.Sort(static (
                left,
                right
            ) => Nullable.Compare(left.snapshot.siblingIndex, right.snapshot.siblingIndex));
        }
        PublishRows();
        return true;
    }

    private void Toggle(Node node)
    {
        node.expanded = !node.expanded;
        PublishRows();
        SyncSelection();
    }

    private void PublishRows()
    {
        // Only the flattened data is proportional to the scene. The ListBox realizes rows in its viewport.
        List<Node> visible = [];
        var pending = new Stack<Node>();
        Push(m_roots);
        while (pending.TryPop(out Node? node))
        {
            node.level = node.parent is null ? 0 : node.parent.level + 1;
            node.index = visible.Count;
            visible.Add(node);
            if (node.expanded && node.children is { } children)
            {
                Push(children);
            }
        }
        m_syncingSelection = true;
        try
        {
            Node? anchor = Selection.AnchorIndex is >= 0 and int anchored && anchored < m_rows.Count ? m_rows[anchored] : null;
            int kept = 0;
            int shared = Math.Min(m_rows.Count, visible.Count);
            while (kept < shared && m_rows[kept] == visible[kept])
            {
                kept++;
            }
            int trailing = 0;
            while (trailing < shared - kept && m_rows[m_rows.Count - 1 - trailing] == visible[visible.Count - 1 - trailing])
            {
                trailing++;
            }
            int retired = m_rows.Count - kept - trailing;
            for (int index = kept; index < kept + retired; index++)
            {
                Node row = m_rows[index];
                if (row.index >= visible.Count || row.index >= 0 && visible[row.index] != row)
                {
                    row.index = -1;
                }
            }

            // Rows outside the changed range keep their containers; replacing the list would realize the viewport again.
            if (retired != 0)
            {
                m_rows.RemoveRange(kept, retired);
            }
            if (visible.Count - kept - trailing is > 0 and int added)
            {
                m_rows.InsertRange(kept, visible.GetRange(kept, added));
            }
            // The selection model does not move its range anchor with the row it was set on.
            if (anchor is { index: >= 0 } && Selection.AnchorIndex != anchor.index)
            {
                Selection.AnchorIndex = anchor.index;
            }
            RefreshVisibleRows();
        }
        finally
        {
            m_syncingSelection = false;
        }

        void Push(List<Node> siblings)
        {
            for (int index = siblings.Count - 1; index >= 0; index--)
            {
                pending.Push(siblings[index]);
            }
        }
    }

    private void RefreshVisibleRows()
    {
        foreach (Row row in GetRealizedContainers().OfType<Row>())
        {
            if (row.DataContext is Node node)
            {
                row.Bind(node, m_icons);
            }
        }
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
        EditorObjectReference[] selected = SelectedItems!.Cast<Node>().Select(item => item.snapshot.reference).ToArray();
        EditorObjectReference? anchor = (SelectedItem as Node)?.snapshot.reference;
        EditorObjectReference? primary = endpoint?.reference;
        EditorPlayModeState queuedState = playState;
        m_enqueueSelection(() =>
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
        ListBoxItem? item = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        bool pointer = args.TryGetPosition(this, out _);
        item ??= pointer ? null : ContainerFromIndex(SelectedIndex) as ListBoxItem;
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        AddCreation("New Scene", new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        if (item?.DataContext is Node { snapshot: { kind: SceneObjectKind.Scene or SceneObjectKind.Object } destination })
        {
            AddCreation(
                destination.kind == SceneObjectKind.Scene ? "Create Object" : "Create Child Object",
                new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [destination.reference])
            );
        }
        AvaloniaItemActions.Selection actions = ItemActions(item?.DataContext as Node);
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

    private SceneObjectSnapshot Current(Node node)
        => m_projectionVersion.HasValue && m_queries?.FindHierarchyTarget(node.snapshot.reference) is { } current
           ? current
           : node.snapshot;

    private AvaloniaItemActions.Selection ItemActions(Node? item)
    {
        if (item?.snapshot is not SceneObjectSnapshot { isEditable: true } target)
        {
            return default;
        }
        SceneObjectSnapshot[] selected = SelectedItems!.Contains(item)
                                         ? SelectedItems.Cast<Node>().Select(Current).ToArray()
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

    internal sealed class Node(SceneObjectSnapshot snapshot)
    {
        internal SceneObjectSnapshot snapshot { get; set; } = snapshot;
        internal Node? previousParent { get; set; }
        internal Node? parent { get; set; }
        internal List<Node>? children { get; set; }
        internal bool expanded { get; set; } = true;
        internal bool hasChildren => children is { Count: > 0 };
        internal int level { get; set; }
        internal int index { get; set; } = -1;
    }

    private sealed class Row : ListBoxItem
    {
        private readonly Grid m_header;
        private readonly Grid m_label;
        private readonly TextBlock m_glyph;
        private readonly InlineEditableCaption m_caption;
        private readonly ToggleButton m_toggle;
        private readonly EditorTreeGuide m_guide;
        private (Guid type, long catalog, long assets, long registration)? m_icon;
        private (int level, double unit)? m_indent;

        internal Row(AvaloniaHierarchy tree)
        {
            m_label = EditorIcon.Label(EditorIcon.Resolve(IconIDs.OBJECT), string.Empty, out m_glyph, out TextBlock caption);
            m_caption = InlineEditableCaption.ReplaceLabel(m_label, caption);
            tree.m_itemActions.BindRename(m_caption, () => IsSelected ? tree.ItemActions(DataContext as Node) : default);
            m_toggle = new ToggleButton { Classes = { "editor-disclosure" }, Focusable = false };
            m_toggle.Click += (
                _,
                args
            ) =>
            {
                if (DataContext is Node node)
                {
                    tree.Toggle(node);
                }
                args.Handled = true;
            };
            m_guide = new EditorTreeGuide { IsHitTestVisible = false };
            m_header = new Grid();
            m_header.Children.Add(m_guide);
            m_header.Children.Add(m_label);
            m_toggle.HorizontalAlignment = HorizontalAlignment.Left;
            m_label.VerticalAlignment = VerticalAlignment.Center;
            // Recycling clears the local item value. Keep the visual tree with its container across bindings.
            SetValue(ContentProperty, m_header, BindingPriority.Template);
        }

        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(ListBoxItem);

        internal void Bind(
            Node node,
            EditorTypeIcons? icons
        ) {
            SceneObjectSnapshot item = node.snapshot;
            Classes.Set("scene-row", item.kind == SceneObjectKind.Scene);
            AutomationProperties.SetName(this, item.name);
            m_caption.text = item.name;
            (Guid, long, long, long) icon = (
                item.typeID, icons?.catalogVersion ?? -1, icons?.assetRevision ?? -1, icons?.revision ?? -1
            );
            if (m_icon != icon)
            {
                EditorIcon.SetGlyph(m_glyph, icons?.GetTypeIcon(item.typeID, IconIDs.OBJECT) ?? EditorIcon.Resolve(IconIDs.OBJECT));
                m_icon = icon;
            }
            // Recycled containers rejoin the logical tree. Only branches need a styled disclosure.
            if (node.hasChildren)
            {
                m_toggle.IsChecked = node.expanded;
                if (m_toggle.Parent is null) m_header.Children.Add(m_toggle);
            }
            else if (m_toggle.Parent is not null)
            {
                m_header.Children.Remove(m_toggle);
            }
            m_guide.InvalidateVisual();
            double unit = this.TryFindResource("TreeViewItemIndent", ActualThemeVariant, out object? resource)
                          && resource is double indent ? indent : 16;
            if (m_indent == (node.level, unit)) return;
            m_indent = (node.level, unit);
            m_toggle.Width = unit;
            m_toggle.Margin = new Thickness(node.level * unit, 0, 0, 0);
            m_label.Margin = new Thickness((node.level + 1) * unit + 4, 0, 0, 0);
            m_guide.indent = unit;
        }
    }
}
