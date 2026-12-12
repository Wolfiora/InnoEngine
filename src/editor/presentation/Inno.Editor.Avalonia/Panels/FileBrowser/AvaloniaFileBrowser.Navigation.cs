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
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

using ShapePath = Avalonia.Controls.Shapes.Path;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser
{
    private readonly TreeView m_folders = new();
    private readonly TreeViewItem m_plugins = CreateFolderItem("Plugin", isExpanded: true);
    private readonly Dictionary<AssetPath, TreeViewItem> m_folderItems = [];
    private readonly Dictionary<AssetPath, TreeViewItem> m_assetItems = [];
    private readonly Dictionary<AssetSourceID, AssetSourceMount> m_fileMounts = [];
    private readonly HashSet<AssetSourceID> m_writableSources = [];
    private readonly Stack<AssetPath?> m_backHistory = new();
    private readonly Stack<AssetPath?> m_forwardHistory = new();
    private HashSet<Guid> m_expandedAssets = [];

    private void AddBrowserPanes()
    {
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,4,3*") };
        AutomationProperties.SetName(m_folders, "File tree");
        m_folders.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (m_updating || m_folders.SelectedItem is not TreeViewItem item)
            {
                return;
            }
            if (item.Tag is EntryRow entry)
            {
                if (m_assetDragPress is not null)
                {
                    return;
                }
                if (entry.isDirectory)
                {
                    Navigate(entry.path);
                    return;
                }
                Navigate(entry.parent);
                if (entry.child is not null)
                {
                    SelectChild(entry);
                }
                else
                {
                    Enqueue(new EditorActionRequest("editor/select", [entry.reference]));
                }
            }
            else
            {
                Navigate(item.Tag is AssetPath path ? path : null);
            }
        };
        m_folders.DoubleTapped += (
            _,
            args
        ) =>
        {
            if (InlineEditableCaption.IsEditingSource(args.Source))
            {
                return;
            }
            if ((args.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.Tag is EntryRow entry)
            {
                args.Handled = true;
                OpenEntry(entry);
            }
        };
        m_folders.AddHandler(
            KeyDownEvent,
            (
                _,
                args
            ) =>
            {
                if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.None
                    && m_folders.SelectedItem is TreeViewItem { Tag: EntryRow entry }
                    && !InlineEditableCaption.IsEditingSource(args.Source)
                ) {
                    OpenEntry(entry);
                    args.Handled = true;
                }
            },
            RoutingStrategies.Tunnel
        );
        panes.Children.Add(m_folders);
        var splitter = new GridSplitter
        {
            Classes = { "asset-divider" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        SetColumn(splitter, 1);
        panes.Children.Add(splitter);
        Grid contents = CreateContentsPane();
        SetColumn(contents, 2);
        panes.Children.Add(contents);
        SetRow(panes, 1);
        Children.Add(panes);
    }

    private void RefreshFolders(
        AssetEditingModule assets,
        EditorTypeIcons icons
    ) {
        AssetPipeline pipeline = assets.pipeline;
        var previous = new HashSet<AssetPath>(m_folderItems.Keys);
        var expanded = new HashSet<AssetPath>(
            m_folderItems
                .Where(static pair => pair.Value.IsExpanded)
                .Select(static pair => pair.Key)
        );
        m_updating = true;
        try
        {
            m_expandedAssets = m_assetItems.Values.Where(static item => item.IsExpanded)
                .Select(static item => ((EntryRow)item.Tag!).reference.persistentID)
                .ToHashSet();
            m_folderItems.Clear();
            m_assetItems.Clear();
            m_fileMounts.Clear();
            m_writableSources.Clear();
            m_plugins.Items.Clear();
            foreach (AssetSourceMount mount in pipeline.sourceMounts
                .Where(mount => mount.id == AssetSourceID.project || assets.IsPluginSource(mount.id))
                .OrderByDescending(static mount => mount.id == AssetSourceID.project)
                .ThenBy(static mount => mount.id.value, StringComparer.Ordinal)
            ) {
                m_fileMounts.Add(mount.id, mount);
                bool project = mount.id == AssetSourceID.project;
                if (project && !mount.isReadOnly)
                {
                    m_writableSources.Add(mount.id);
                }
                var root = new AssetPath(mount.id, string.Empty);
                string label = project ? "Assets" : mount.id.value;
                TreeViewItem folder = CreateFolder(pipeline, icons, root, label, previous, expanded);
                if (!project)
                {
                    m_plugins.Items.Add(folder);
                }
            }
            if (m_directory is { } directory && !m_folderItems.ContainsKey(directory))
            {
                var root = new AssetPath(directory.source, string.Empty);
                SetDirectory(m_folderItems.ContainsKey(root) ? root : null);
            }
        }
        finally
        {
            m_updating = false;
        }
    }

    private void Navigate(AssetPath? directory)
    {
        if (m_directory == directory)
        {
            return;
        }
        m_backHistory.Push(m_directory);
        m_forwardHistory.Clear();
        SetDirectory(directory);
    }

    private void NavigateHistory(
        Stack<AssetPath?> history,
        Stack<AssetPath?> opposite
    ) {
        if (SkipUnavailable(history) && history.TryPop(out AssetPath? directory))
        {
            opposite.Push(m_directory);
            SetDirectory(directory);
        }
    }

    private void SetDirectory(AssetPath? directory)
    {
        m_directory = directory;
        m_search.Clear();
        m_refreshEntries = true;
        ResetLocation();
        UpdateNavigationButtons();
    }

    private void UpdateNavigationButtons()
    {
        m_back.IsEnabled = SkipUnavailable(m_backHistory);
        m_forward.IsEnabled = SkipUnavailable(m_forwardHistory);
    }

    private bool SkipUnavailable(Stack<AssetPath?> history)
    {
        while (history.TryPeek(out AssetPath? candidate))
        {
            if (candidate != m_directory && (candidate is null || m_folderItems.ContainsKey(candidate.Value)))
            {
                return true;
            }
            _ = history.Pop();
        }
        return false;
    }

    private TreeViewItem CreateFolder(
        AssetPipeline pipeline,
        EditorTypeIcons icons,
        AssetPath path,
        string label,
        HashSet<AssetPath> previous,
        HashSet<AssetPath> expanded
    ) {
        TreeViewItem item = CreateFolderItem(
            label,
            expanded.Contains(path) || (path.localPath.Length == 0 && !previous.Contains(path)),
            out TextBlock caption
        );
        m_itemActions.BindRename(
            InlineEditableCaption.ReplaceLabel((Panel)item.Header!, caption),
            () => ReferenceEquals(m_folders.SelectedItem, item) ? EntryActions(item.Tag as EntryRow, includeSelection: false) : default
        );
        item.Tag = path;
        m_folderItems.Add(path, item);
        foreach (AssetFileEntry child in OrderEntries(pipeline.GetFileSystemChildren(path).Where(entry => entry.source == path.source)))
        {
            if (child.isDirectory)
            {
                TreeViewItem folder = CreateFolder(pipeline, icons, child.assetPath, child.name, previous, expanded);
                folder.Tag = CreateEntry(icons, child);
                item.Items.Add(folder);
            }
            else
            {
                EntryRow entry = CreateEntry(icons, child);
                Grid header = EditorIcons.Label(entry.icon, entry.name, out _, out TextBlock assetCaption);
                var asset = new TreeViewItem { Tag = entry, Header = header };
                m_itemActions.BindRename(
                    InlineEditableCaption.ReplaceLabel(header, assetCaption),
                    () => ReferenceEquals(m_folders.SelectedItem, asset) ? EntryActions(entry, includeSelection: false) : default
                );
                if (pipeline.TryGetPersistentID(entry.path, out Guid parentID))
                {
                    foreach (AssetChildInfo descriptor in pipeline.GetChildren(parentID))
                    {
                        EntryRow row = CreateChildEntry(icons, entry, descriptor);
                        var childItem = new TreeViewItem { Tag = row, Header = EditorIcons.Label(row.icon, row.name) };
                        AutomationProperties.SetName(childItem, row.name);
                        asset.Items.Add(childItem);
                    }
                }
                asset.IsExpanded = m_expandedAssets.Contains(entry.reference.persistentID);
                AutomationProperties.SetName(asset, entry.name);
                m_assetItems.Add(entry.path, asset);
                item.Items.Add(asset);
            }
        }
        return item;
    }

    private void SyncFolder()
    {
        bool project = m_directory?.source == AssetSourceID.project;
        m_source.SelectedIndex = project ? 0 : 1;
        TreeViewItem? root = project ? m_folderItems.GetValueOrDefault(AssetPath.Project(string.Empty)) : m_plugins;
        if (m_folders.Items.Count != 1 || !ReferenceEquals(m_folders.Items[0], root))
        {
            m_folders.Items.Clear();
            if (root is not null)
            {
                m_folders.Items.Add(root);
            }
        }
        if (m_directory is not { } directory)
        {
            m_folders.SelectedItem = m_plugins;
            return;
        }
        if (!project)
        {
            m_plugins.IsExpanded = true;
        }
        m_folders.SelectedItem = m_folderItems.GetValueOrDefault(directory);
        string path = directory.localPath;
        while (path.Length != 0)
        {
            path = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
            if (m_folderItems.TryGetValue(new AssetPath(directory.source, path), out TreeViewItem? ancestor))
            {
                ancestor.IsExpanded = true;
            }
        }
    }

    private static TreeViewItem CreateFolderItem(
        string label,
        bool isExpanded
    ) => CreateFolderItem(label, isExpanded, out _);

    private static TreeViewItem CreateFolderItem(
        string label,
        bool isExpanded,
        out TextBlock caption
    ) {
        Grid header = EditorIcons.Label(EditorIcons.Resolve(IconIDs.FOLDER), label, out TextBlock glyph, out caption);
        var item = new TreeViewItem { Header = header, IsExpanded = isExpanded };
        AutomationProperties.SetName(item, label);
        item.PropertyChanged += (
            _,
            args
        ) =>
        {
            if (args.Property == TreeViewItem.IsExpandedProperty || args.Property == ItemsControl.ItemCountProperty)
            {
                glyph.Text = item.IsExpanded && item.ItemCount > 0 ? EditorIcons.FOLDER_OPEN : EditorIcons.FOLDER;
            }
        };
        return item;
    }

    private static Button CreateNavigationButton(
        Geometry geometry,
        string label
    ) {
        var icon = new ShapePath
        {
            Classes = { "asset-navigation-icon" },
            Data = geometry
        };
        var button = new Button { Classes = { "toolbar", "asset-navigation" }, Content = icon, IsEnabled = false };
        ToolTip.SetTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }
}
