using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser
{
    private readonly TreeView m_folders = new();
    private readonly Dictionary<AssetPath, TreeViewItem> m_folderItems = [];
    private readonly HashSet<AssetSourceID> m_writableSources = [];

    private void AddBrowserPanes()
    {
        var panes = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,4,3*") };
        AutomationProperties.SetName(m_folders, "Asset folders");
        m_folders.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_updating && m_folders.SelectedItem is TreeViewItem { Tag: AssetPath path })
            {
                Navigate(path);
            }
        };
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
        SetColumn(m_entries, 2);
        panes.Children.Add(m_entries);
        SetRow(panes, 1);
        Children.Add(panes);
    }

    private void RefreshFolders(AssetEditingModule assets)
    {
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
            m_folderItems.Clear();
            m_writableSources.Clear();
            m_folders.Items.Clear();
            foreach (AssetSourceMount mount in pipeline.sourceMounts
                .Where(mount => mount.id == AssetSourceID.project || assets.IsPluginSource(mount.id))
                .OrderByDescending(static mount => mount.id == AssetSourceID.project)
                .ThenBy(static mount => mount.id.value, StringComparer.Ordinal)
            ) {
                if (!mount.isReadOnly)
                {
                    m_writableSources.Add(mount.id);
                }
                var root = new AssetPath(mount.id, string.Empty);
                string label = mount.id == AssetSourceID.project ? "Assets" : mount.id.value;
                m_folders.Items.Add(CreateFolder(pipeline, root, label, previous, expanded));
            }
            if (!m_folderItems.ContainsKey(new AssetPath(m_directory.source, string.Empty)))
            {
                Navigate(AssetPath.Project(string.Empty));
            }
        }
        finally
        {
            m_updating = false;
        }
    }

    private TreeViewItem CreateFolder(
        AssetPipeline pipeline,
        AssetPath path,
        string label,
        HashSet<AssetPath> previous,
        HashSet<AssetPath> expanded
    ) {
        var item = new TreeViewItem
        {
            Tag = path,
            Header = EditorIcons.Label(EditorIcons.C_FOLDER, label),
            IsExpanded = expanded.Contains(path) || (path.localPath.Length == 0 && !previous.Contains(path))
        };
        AutomationProperties.SetName(item, label);
        m_folderItems.Add(path, item);
        foreach (AssetFileEntry child in pipeline.GetFileSystemChildren(path)
            .Where(entry => entry.source == path.source && entry.isDirectory)
            .OrderBy(static entry => entry.name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.name, StringComparer.Ordinal)
        ) {
            item.Items.Add(CreateFolder(pipeline, child.assetPath, child.name, previous, expanded));
        }
        return item;
    }

    private void SyncFolder()
    {
        if (!m_folderItems.TryGetValue(m_directory, out TreeViewItem? folder))
        {
            m_folders.SelectedItem = null;
            return;
        }
        m_folders.SelectedItem = folder;
        string path = m_directory.localPath;
        while (path.Length != 0)
        {
            path = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? string.Empty;
            if (m_folderItems.TryGetValue(new AssetPath(m_directory.source, path), out TreeViewItem? ancestor))
            {
                ancestor.IsExpanded = true;
            }
        }
    }
}
