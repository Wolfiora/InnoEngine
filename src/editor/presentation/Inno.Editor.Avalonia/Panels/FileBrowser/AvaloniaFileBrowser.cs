using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser : Grid
{
    private readonly EditorIcons m_icons = new();
    private readonly AvaloniaRenameGesture m_rename = new();
    private readonly IEditorInteractionHost m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorActionRequest> m_execute;
    private readonly AvaloniaItemActions m_itemActions;
    private readonly ListBox m_entries = new() { SelectionMode = SelectionMode.Multiple };
    private readonly ComboBox m_source = new() { ItemsSource = new[] { "Assets", "Plugin" }, SelectedIndex = 0 };
    private readonly Button m_back;
    private readonly Button m_forward;
    private readonly Button m_createFolder;

    private AssetPath? m_directory = new AssetPath(new AssetSourceID(), string.Empty);
    private long m_assetRevision = -1;
    private ulong m_selectionVersion;
    private bool m_refreshEntries = true;
    private bool m_updating;
    private long m_iconRegistrationRevision;
    private long m_iconCatalogVersion = -1;

    internal AvaloniaFileBrowser(
        IEditorInteractionHost interactions,
        Action<Action> enqueue,
        Action<EditorActionRequest> execute
    ) {
        m_plugins = CreateFolderItem("Plugin", isExpanded: true);
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_execute = execute;
        m_back = CreateNavigationButton(Geometry.Parse("M 10 4 L 6 8 L 10 12"), "Back");
        m_forward = CreateNavigationButton(Geometry.Parse("M 6 4 L 10 8 L 6 12"), "Forward");
        m_createFolder = CreateNavigationButton(
            Geometry.Parse(
                "M 1.5 4 Q 1.5 3 2.5 3 H 5.5 L 7 5 H 13.5 Q 14.5 5 14.5 6 V 12 Q 14.5 13 13.5 13 H 2.5 Q 1.5 13 1.5 12 Z M 6 9 H 10 M 8 7 V 11"
            ),
            "New Folder"
        );
        m_itemActions = new AvaloniaItemActions(interactions, Enqueue);
        RowDefinitions = new RowDefinitions("Auto,*");

        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,Auto,*"),
            Margin = new Thickness(6, 2),
            ColumnSpacing = 2
        };
        AutomationProperties.SetName(m_source, "File source");
        toolbar.Children.Add(m_source);
        SetColumn(m_back, 1);
        toolbar.Children.Add(m_back);
        SetColumn(m_forward, 2);
        toolbar.Children.Add(m_forward);
        SetColumn(m_createFolder, 3);
        toolbar.Children.Add(m_createFolder);
        AddLocationField(toolbar);
        Children.Add(toolbar);

        m_source.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_updating)
            {
                Navigate(m_source.SelectedIndex == 0 ? new AssetPath(new AssetSourceID(), string.Empty) : null);
            }
        };

        m_back.Click += (
            _,
            _
        ) => NavigateHistory(m_backHistory, m_forwardHistory);
        m_forward.Click += (
            _,
            _
        ) => NavigateHistory(m_forwardHistory, m_backHistory);
        m_createFolder.Click += (
            _,
            _
        ) =>
        {
            if (m_directory is { } directory && m_writableSources.Contains(directory.source))
            {
                Enqueue(CreateFolderRequest(directory));
            }
        };
        m_entries.DoubleTapped += (
            _,
            args
        ) =>
        {
            ListBoxItem? item = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (!m_rename.IsEditingSource(args.Source) && item?.DataContext is EntryRow entry)
            {
                OpenEntry(entry);
                args.Handled = true;
            }
        };
        m_entries.AddHandler(
            KeyDownEvent,
            (
                _,
                args
            ) =>
            {
                if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None && m_entries.SelectedItem is EntryRow selected
                    && !m_rename.IsEditingSource(args.Source)
                ) {
                    OpenEntry(selected);
                    args.Handled = true;
                }
            },
            RoutingStrategies.Tunnel
        );
        m_entries.ContextRequested += OnEntriesContextRequested;
        m_folders.ContextRequested += OnFoldersContextRequested;
        m_itemActions.Bind(
            m_entries,
            () => EntryActions(m_entries.SelectedItem as EntryRow, includeSelection: true),
            () => m_entries.ContainerFromIndex(m_entries.SelectedIndex)
        );
        m_itemActions.Bind(
            m_folders,
            () => EntryActions((m_folders.SelectedItem as TreeViewItem)?.Tag as EntryRow, includeSelection: false),
            () => m_folders.SelectedItem as TreeViewItem
        );
        BindAssetDrag();
        m_entries.SelectionChanged += (
            _,
            args
        ) =>
        {
            if (!m_updating && m_assetDragPress is null && ReferenceEquals(args.Source, m_entries))
            {
                if (args.AddedItems.OfType<EntryRow>().LastOrDefault() is { child: not null } child)
                {
                    SelectChild(child);
                }
                else
                {
                    QueueEntrySelection(args.AddedItems.OfType<EntryRow>().LastOrDefault());
                }
            }
        };
        AddBrowserPanes();
    }

    internal void Advance(
        AssetEditingModule assets,
        EditorTypeIcons icons
    ) {
        AssetPipeline pipeline = assets.pipeline;
        if (!pipeline.isInitialized)
        {
            return;
        }
        if (m_assetRevision != pipeline.revision || m_iconRegistrationRevision != icons.revision
            || m_iconCatalogVersion != icons.catalogVersion
        ) {
            m_assetRevision = pipeline.revision;
            m_iconRegistrationRevision = icons.revision;
            m_iconCatalogVersion = icons.catalogVersion;
            m_refreshEntries = true;
            RefreshFolders(assets, icons);
        }
        if (m_refreshEntries)
        {
            m_refreshEntries = false;
            RefreshEntries(pipeline, icons);
        }
        else if (m_selectionVersion != m_interactions.selection.version)
        {
            SyncSelection();
        }
    }

    private void RefreshEntries(
        AssetPipeline pipeline,
        EditorTypeIcons icons
    ) {
        AssetPath? directory = m_directory;
        m_location.IsEnabled = true;
        UpdateNavigationButtons();
        m_createFolder.IsEnabled = directory is { } selected
                                   && m_writableSources.Contains(selected.source)
                                   && m_interactions.Query(CreateFolderRequest(selected)).canExecute;
        string search = m_search.Text?.Trim() ?? string.Empty;
        EntryRow[] entries = ReadEntries(pipeline, icons, directory, search);
        m_noSearchResults.IsVisible = search.Length > 0 && entries.Length == 0;
        m_updating = true;
        try
        {
            m_entries.ItemsSource = entries;
            SyncFolder();
            ApplySelection(entries);
        }
        finally
        {
            m_updating = false;
        }
    }

    private void SyncSelection()
    {
        if (m_entries.ItemsSource is EntryRow[] entries)
        {
            m_updating = true;
            try
            {
                ApplySelection(entries);
            }
            finally
            {
                m_updating = false;
            }
        }
    }

    private void ApplySelection(EntryRow[] entries)
    {
        EditorSelectionSnapshot selection = m_interactions.GetSelection();
        m_selectionVersion = selection.version;
        HashSet<EditorObjectReference> references = selection.references.ToHashSet();
        HashSet<Guid> selectedIDs = selection.references.Select(static reference => reference.persistentID).ToHashSet();
        EntryRow[] selected = entries.Where(entry => (
            entry.child is { } child
            ? selectedIDs.Contains(child.persistentID)
            : references.Contains(entry.reference)
        )).ToArray();
        if (m_entries.Selection.Count != selected.Length || selected.Any(entry => !m_entries.SelectedItems!.Contains(entry)))
        {
            EntryRow? anchor = Array.Find(selected, entry => (
                entry.child is { } child
                ? child.persistentID == selection.primaryReference?.persistentID
                : entry.reference.runtimeIdentity == selection.anchor
            ));
            m_entries.SelectedItem = anchor;
            foreach (EntryRow entry in selected)
            {
                if (entry != anchor)
                {
                    m_entries.SelectedItems!.Add(entry);
                }
            }
        }
        if (Array.Find(
            selected,
            entry => entry.child is null && entry.reference == selection.primaryReference
        ) is EntryRow { isDirectory: false } asset
            && asset.parent == m_directory && m_assetItems.TryGetValue(asset.path, out TreeViewItem? item)
        ) {
            m_folders.SelectedItem = item;
        }
        else if (m_folders.SelectedItem is TreeViewItem { Tag: EntryRow row }
                 && row.child?.persistentID != selection.primaryReference?.persistentID
        ) {
            SyncFolder();
        }
    }

    private void QueueEntrySelection(EntryRow? endpoint)
    {
        List<EditorObjectReference> selected = m_entries.SelectedItems!.OfType<EntryRow>()
            .Where(static entry => entry.child is null)
            .Select(static entry => entry.reference)
            .ToList();
        if (endpoint is not null && selected.Remove(endpoint.reference))
        {
            selected.Add(endpoint.reference);
        }
        int anchorIndex = m_entries.Selection.AnchorIndex;
        EditorObjectReference? anchor = anchorIndex >= 0 && anchorIndex < m_entries.ItemCount
                                        && m_entries.Items[anchorIndex] is EntryRow row ? row.reference : null;
        object? source = m_entries.ItemsSource;
        m_enqueue(() =>
        {
            if (!ReferenceEquals(source, m_entries.ItemsSource))
            {
                return;
            }
            if (selected.Count <= 1)
            {
                m_execute(new EditorActionRequest(selected.Count == 0 ? "editor/clear-selection" : "editor/select", selected));
                return;
            }
            var targets = new List<IdentityObject>(selected.Count);
            IdentityObject? anchorTarget = null;
            foreach (EditorObjectReference reference in selected)
            {
                if (!m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
                    || target?.identity.persistentID != reference.persistentID
                ) {
                    return;
                }
                targets.Add(target);
                if (reference == anchor)
                {
                    anchorTarget = target;
                }
            }
            m_interactions.SetSelection(targets, anchorTarget);
        });
    }

    private void OpenEntry(EntryRow entry)
    {
        if (entry.child is not null)
        {
            SelectChild(entry);
            return;
        }
        if (entry.isDirectory)
        {
            Navigate(entry.path);
            return;
        }
        Enqueue(new EditorActionRequest(AssetActionIDs.OPEN, [entry.reference]));
    }

    private EditorActionRequest CreateFolderRequest(AssetPath directory)
        => m_interactions.CreateRequest(AssetActionIDs.CREATE_FOLDER, directory.ToString());

    private void Enqueue(EditorActionRequest request) => m_enqueue(() => m_execute(request));

    private void OnEntriesContextRequested(
        object? sender,
        ContextRequestedEventArgs args
    ) {
        ListBoxItem? item = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        bool pointer = args.TryGetPosition(m_entries, out _);
        item ??= pointer ? null : m_entries.ContainerFromIndex(m_entries.SelectedIndex) as ListBoxItem;
        EntryRow? entry = item?.DataContext as EntryRow;
        args.Handled = true;
        OpenContextMenu(item is null ? m_entries : item, pointer, m_directory, entry, includeSelection: true);
    }

    private void OnFoldersContextRequested(
        object? sender,
        ContextRequestedEventArgs args
    ) {
        TreeViewItem? item = (args.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        bool pointer = args.TryGetPosition(m_folders, out _);
        item ??= pointer ? null : m_folders.SelectedItem as TreeViewItem;
        args.Handled = true;
        OpenContextMenu(
            item is null ? m_folders : item,
            pointer,
            item?.Tag is AssetPath folder ? folder : m_directory,
            item?.Tag as EntryRow
        );
    }

    private void OpenContextMenu(
        Control anchor,
        bool pointer,
        AssetPath? directory,
        EntryRow? entry = null,
        bool includeSelection = false
    ) {
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        if (entry is not null)
        {
            var openRequest = new EditorActionRequest(AssetActionIDs.OPEN, [entry.reference]);
            var open = new MenuItem
            {
                Header = "Open",
                IsEnabled = entry.child is not null || entry.isDirectory || m_interactions.Query(openRequest).canExecute
            };
            open.Click += (
                _,
                _
            ) => OpenEntry(entry);
            menu.Items.Add(open);
            if (entry.isSample)
            {
                var importRequest = new EditorActionRequest(
                    AssetActionIDs.IMPORT_SAMPLE,
                    [entry.reference],
                    "panel/" + FileBrowserPanel.ID
                );
                menu.Items.Add(CreateActionItem("Import Sample", importRequest));
            }
            m_itemActions.AddMenu(menu, anchor, EntryActions(entry, includeSelection));
        }
        AssetPath? destination = entry is { isDirectory: true } ? entry.path : entry?.parent ?? directory;
        if (destination is { } writable && m_writableSources.Contains(writable.source))
        {
            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new Separator());
            }
            menu.Items.Add(CreateActionItem("New Folder", CreateFolderRequest(writable)));
            AddShaderMenu(menu, writable);
            AddAssetCreationItems(menu, writable);
        }
        if (menu.Items.Count > 0)
        {
            menu.Open(anchor);
        }
    }

    private AvaloniaItemActions.Selection EntryActions(
        EntryRow? entry,
        bool includeSelection
    ) {
        if (entry is not { child: null } || !m_writableSources.Contains(entry.path.source))
        {
            return default;
        }
        EntryRow[] selected = includeSelection && m_entries.SelectedItems?.Contains(entry) == true
                              ? m_entries.SelectedItems.OfType<EntryRow>().ToArray()
                              : [entry];
        EditorObjectReference[] references = selected.Select(static row => row.reference).ToArray();
        EditorActionRequest? delete = selected.All(static row => row.child is null)
                                      ? new EditorActionRequest(AssetActionIDs.DELETE, references)
                                      : null;
        string name = entry.isDirectory ? entry.name : Path.GetFileNameWithoutExtension(entry.name);
        return new AvaloniaItemActions.Selection(
            name,
            selected.Length == 1 ? value => m_interactions.CreateRequest(AssetActionIDs.RENAME, value, [entry.reference]) : null,
            delete
        );
    }

    private void AddShaderMenu(
        ContextMenu menu,
        AssetPath destination
    ) {
        if (!m_interactions.TryGetModule(out ShaderGraphDefinitions? definitions) || definitions is null)
        {
            return;
        }
        var shaders = new MenuItem { Header = "Shader Graph" };
        foreach (ShaderGraphTemplateInfo template in definitions.templates.templates)
        {
            var creation = new AssetCreationRequest { directory = destination.ToString(), template = template.id };
            EditorActionRequest request = m_interactions.CreateRequest(ShaderActionIDs.CREATE_ASSET, creation);
            shaders.Items.Add(CreateActionItem(template.displayName, request));
        }
        if (shaders.Items.Count > 0)
        {
            menu.Items.Add(shaders);
        }
    }

    private void AddAssetCreationItems(
        ContextMenu menu,
        AssetPath destination
    ) {
        if (!m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null)
        {
            return;
        }
        var groups = new Dictionary<string, MenuItem>(StringComparer.OrdinalIgnoreCase);
        foreach (AssetCreationMenuAttribute template in assets.creationTemplates)
        {
            string[] segments = template.menuPath.Split('/');
            ItemsControl parent = menu;
            string groupPath = string.Empty;
            for (int index = 0; index < segments.Length - 1; index++)
            {
                string segment = segments[index];
                groupPath = index == 0 ? segment : groupPath + "/" + segment;
                if (!groups.TryGetValue(groupPath, out MenuItem? group))
                {
                    group = new MenuItem { Header = groupPath == "Data" ? "Data Asset" : segment };
                    groups.Add(groupPath, group);
                    if (index == 0 && template.separatorBeforeGroup)
                    {
                        menu.Items.Add(new Separator());
                    }
                    parent.Items.Add(group);
                }
                parent = group;
            }
            if (segments.Length == 1 && template.separatorBeforeGroup)
            {
                menu.Items.Add(new Separator());
            }
            var creation = new AssetCreationRequest { directory = destination.ToString(), template = template.id };
            parent.Items.Add(CreateActionItem(segments[^1], m_interactions.CreateRequest(AssetActionIDs.CREATE_ASSET, creation)));
        }
    }

    private MenuItem CreateActionItem(
        string label,
        EditorActionRequest request
    ) {
        var item = new MenuItem { Header = label, IsEnabled = m_interactions.Query(request).canExecute };
        item.Click += (
            _,
            _
        ) => Enqueue(request);
        return item;
    }

    private EntryRow[] ReadEntries(
        AssetPipeline pipeline,
        EditorTypeIcons icons,
        AssetPath? directory,
        string search
    ) {
        IEnumerable<AssetFileEntry> entries;
        if (search.Length != 0)
        {
            entries = pipeline.GetFileSystemEntries().Where(entry => entry.assetPath.localPath.Length > 0);
            entries = directory is { } current
                      ? entries.Where(entry => entry.source == current.source)
                      : entries.Where(entry => entry.source != new AssetSourceID() && m_fileMounts.ContainsKey(entry.source));
        }
        else
        {
            entries = directory is { } current
                      ? pipeline.GetFileSystemChildren(current).Where(entry => entry.source == current.source)
                      : [];
        }

        return OrderEntries(entries)
            .SelectMany(entry =>
            {
                EntryRow primary = CreateEntry(icons, entry, search.Length == 0 ? null : DisplaySearchFolder(entry.parentAssetPath));
                if (search.Length == 0)
                {
                    return [primary];
                }
                IEnumerable<EntryRow> children = entry.isDirectory || !pipeline.TryGetPersistentID(entry.assetPath, out Guid parentID)
                    ? []
                    : pipeline.GetChildren(parentID)
                        .Where(child => child.presentation.displayName.Contains(search, StringComparison.OrdinalIgnoreCase))
                        .Select(child => CreateChildEntry(icons, primary, child, primary.path.ToString()));
                return entry.name.Contains(search, StringComparison.OrdinalIgnoreCase) ? children.Prepend(primary) : children;
            })
            .ToArray();
    }

    private void SelectChild(EntryRow entry)
        => m_enqueue(() =>
        {
            if (entry.child is { } child && TryGetChildPipeline(out AssetPipeline pipeline))
            {
                IAssetLookup lookup = pipeline.ForScope(AssetDeploymentScope.AuthoringOnly);
                if (lookup.TryLoad<AssetObject>(child.persistentID, out AssetObject? target) && target is { isMissing: false })
                {
                    m_interactions.SetSelection([target], target);
                }
            }
        });

    private bool TryGetChildPipeline(out AssetPipeline pipeline)
    {
        if (m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null)
        {
            pipeline = assets.pipeline;
            return true;
        }
        pipeline = null!;
        return false;
    }

    private IOrderedEnumerable<AssetFileEntry> OrderEntries(IEnumerable<AssetFileEntry> entries)
        => entries.Where(static entry => entry.identity.runtimeIdentity.HasValue)
            .OrderByDescending(static entry => entry.isDirectory)
            .ThenBy(static entry => entry.name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.name, StringComparer.Ordinal);

    private EntryRow CreateChildEntry(
        EditorTypeIcons icons,
        EntryRow primary,
        AssetChildInfo child,
        string? location = null
    ) => new(
        primary.path,
        primary.parent,
        primary.reference,
        child.presentation.displayName,
        false,
        false,
        child.presentation.iconID is { } iconID ? icons.Resolve(iconID) : icons.GetTypeIcon(child.stableTypeID),
        location,
        child
    );

    private EntryRow CreateEntry(
        EditorTypeIcons icons,
        AssetFileEntry entry,
        string? searchFolder = null
    ) => new(
        entry.assetPath,
        entry.parentAssetPath,
        new EditorObjectReference(entry),
        entry.name,
        entry.isDirectory,
        entry.isSample,
        entry.isDirectory ? m_icons.Resolve(IconIDs.FOLDER) : icons.GetAssetIcon(entry.assetPath),
        searchFolder
    );

    private string DisplaySearchFolder(AssetPath folder)
    {
        string location = FormatLocation(folder, editing: true);
        return folder.source == new AssetSourceID()
               ? @"Assets:\" + (location.Length > 0 ? location : "~")
               : @"Plugins:\" + location;
    }

    private sealed record EntryRow(
        AssetPath path,
        AssetPath parent,
        EditorObjectReference reference,
        string name,
        bool isDirectory,
        bool isSample,
        EditorIcon icon,
        string? searchFolder,
        AssetChildInfo? child = null
    );
}
