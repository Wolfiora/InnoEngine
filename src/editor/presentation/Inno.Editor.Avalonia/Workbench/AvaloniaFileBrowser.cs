using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaFileBrowser : Grid
{
    private readonly EditorInteractions m_interactions;
    private readonly Action<Action> m_enqueue;
    private readonly Action<EditorActionRequest> m_execute;
    private readonly ListBox m_entries = new();
    private readonly Button m_parent = new() { Content = "Up" };
    private readonly Button m_createFolder = new() { Content = "New Folder" };
    private readonly Button m_createShader = new() { Content = "New Shader", IsVisible = false };
    private readonly Button m_open = new() { Content = "Open" };
    private readonly Button m_importSample = new() { Content = "Import Sample", IsVisible = false };
    private readonly TextBlock m_location = new() { VerticalAlignment = VerticalAlignment.Center };
    private AssetPath m_directory = AssetPath.Project(string.Empty);
    private long m_assetRevision = -1;
    private ulong m_selectionVersion;
    private bool m_refreshEntries = true;
    private bool m_updating;

    internal AvaloniaFileBrowser(
        EditorInteractions interactions,
        Action<Action> enqueue,
        Action<EditorActionRequest> execute
    ) {
        m_interactions = interactions;
        m_enqueue = enqueue;
        m_execute = execute;
        RowDefinitions = new RowDefinitions("Auto,*");

        var toolbar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 4),
            ItemSpacing = 6,
            LineSpacing = 4
        };
        toolbar.Children.Add(m_parent);
        toolbar.Children.Add(m_open);
        toolbar.Children.Add(m_importSample);
        toolbar.Children.Add(m_createFolder);
        toolbar.Children.Add(m_createShader);
        m_location.TextTrimming = TextTrimming.CharacterEllipsis;
        m_location.Margin = new Thickness(8, 0, 8, 4);
        Children.Add(new StackPanel { Children = { toolbar, m_location } });

        m_parent.Click += (
            _,
            _
        ) =>
        {
            string path = Path.GetDirectoryName(m_directory.localPath)?.Replace('\\', '/') ?? string.Empty;
            Navigate(new AssetPath(m_directory.source, path));
        };
        m_createFolder.Click += (
            _,
            _
        ) =>
        {
            string location = m_directory.ToString();
            m_enqueue(() => m_execute(m_interactions.CreateRequest(AssetActionIDs.C_CREATE_FOLDER, location)));
        };
        m_open.Click += (
            _,
            _
        ) => OpenSelected();
        m_importSample.Click += (
            _,
            _
        ) =>
        {
            if (m_entries.SelectedItem is EntryRow { isSample: true } selected)
            {
                var request = new EditorActionRequest(
                    AssetActionIDs.C_IMPORT_SAMPLE,
                    [selected.reference],
                    "panel/" + AvaloniaStandardPanel.C_ASSETS
                );
                m_enqueue(() => m_execute(request));
            }
        };
        m_createShader.Click += (
            _,
            _
        ) => OpenShaderCreationMenu();
        m_entries.DoubleTapped += (
            _,
            _
        ) => OpenSelected();
        m_entries.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_updating && m_entries.SelectedItem is EntryRow selected)
            {
                m_enqueue(() => m_execute(new EditorActionRequest("editor/select", [selected.reference])));
            }
            m_open.IsEnabled = m_entries.SelectedItem is EntryRow;
        };
        m_entries.ItemTemplate = new FuncDataTemplate<EntryRow>((
            row,
            _
        ) => row is null ? new TextBlock() : EditorIcons.Label(row.isDirectory ? EditorIcons.C_FOLDER : EditorIcons.C_FILE, row.name));
        AddBrowserPanes();
    }

    internal void Advance(AssetEditingModule assets)
    {
        AssetPipeline pipeline = assets.pipeline;
        m_createShader.IsVisible = m_interactions.TryGetModule(out ShaderGraphDefinitions? _);
        if (!pipeline.isInitialized)
        {
            return;
        }
        if (m_assetRevision != pipeline.revision)
        {
            m_assetRevision = pipeline.revision;
            m_refreshEntries = true;
            RefreshFolders(assets);
        }
        if (m_refreshEntries)
        {
            m_refreshEntries = false;
            RefreshEntries(pipeline);
        }
        else if (m_selectionVersion != m_interactions.selection.version)
        {
            SyncSelection();
        }
        if (m_entries.SelectedItem is EntryRow { isSample: true } selected)
        {
            m_importSample.IsVisible = true;
            m_importSample.IsEnabled = m_interactions.Query(
                new EditorActionRequest(AssetActionIDs.C_IMPORT_SAMPLE, [selected.reference], "panel/" + AvaloniaStandardPanel.C_ASSETS)
            ).canExecute;
        }
        else
        {
            m_importSample.IsVisible = false;
        }
    }

    private void RefreshEntries(AssetPipeline pipeline)
    {
        if (m_directory.localPath.Length != 0
            && (!pipeline.TryGetFileSystemEntry(m_directory, out AssetFileEntry directory) || !directory.isDirectory)
        ) {
            m_directory = new AssetPath(m_directory.source, string.Empty);
        }
        m_location.Text = m_directory.localPath.Length == 0 ? "/" : "/" + m_directory.localPath;
        m_parent.IsEnabled = m_directory.localPath.Length != 0;
        m_createFolder.IsEnabled = m_writableSources.Contains(m_directory.source);
        m_createShader.IsEnabled = m_createFolder.IsEnabled;
        EntryRow[] entries = pipeline.GetFileSystemChildren(m_directory)
            .Where(entry => entry.source == m_directory.source && entry.identity.runtimeIdentity.HasValue)
            .OrderByDescending(static entry => entry.isDirectory)
            .ThenBy(static entry => entry.name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static entry => entry.name, StringComparer.Ordinal)
            .Select(static entry => new EntryRow(
                entry.assetPath,
                EditorObjectReference.Capture(entry),
                entry.name,
                entry.isDirectory,
                entry.isSample
            ))
            .ToArray();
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
        m_selectionVersion = m_interactions.selection.version;
        EditorObjectReference? selected = m_interactions.GetSelection().primaryReference;
        m_entries.SelectedItem = Array.Find(entries, entry => entry.reference == selected);
        m_open.IsEnabled = m_entries.SelectedItem is EntryRow;
    }

    private void OpenSelected()
    {
        if (m_entries.SelectedItem is not EntryRow selected)
        {
            return;
        }
        if (selected.isDirectory)
        {
            Navigate(selected.path);
            return;
        }
        m_enqueue(() => m_execute(new EditorActionRequest(AssetActionIDs.C_OPEN, [selected.reference])));
    }

    private void Navigate(AssetPath directory)
    {
        m_directory = directory;
        m_refreshEntries = true;
    }

    private void OpenShaderCreationMenu()
    {
        string location = m_directory.ToString();
        m_enqueue(() =>
        {
            if (!m_interactions.TryGetModule(out ShaderGraphDefinitions? definitions) || definitions is null)
            {
                return;
            }
            var menu = new ContextMenu();
            foreach (ShaderGraphTemplateInfo template in definitions.templates.templates)
            {
                var creation = new AssetCreationRequest { directory = location, template = template.id };
                var item = new MenuItem { Header = template.displayName };
                item.Click += (
                    _,
                    _
                ) => m_enqueue(() => m_execute(m_interactions.CreateRequest(ShaderActionIDs.C_CREATE_ASSET, creation)));
                menu.Items.Add(item);
            }
            m_createShader.ContextMenu = menu;
            menu.Open(m_createShader);
        });
    }

    private sealed record EntryRow(
        AssetPath path,
        EditorObjectReference reference,
        string name,
        bool isDirectory,
        bool isSample
    );
}
