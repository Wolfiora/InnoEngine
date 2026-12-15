using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaEditorModules : Grid
{
    private readonly Func<bool, IReadOnlyList<EditorModuleInfo>> m_read;
    private readonly Func<string?, Control?> m_configuration;
    private readonly TreeView m_tree = new() { Classes = { "editor-module-tree" } };
    private readonly StackPanel m_details = new() { Classes = { "inspector-body" }, Spacing = 6 };
    private readonly TextBox m_search = new() { PlaceholderText = "Search modules and services" };
    private readonly Button m_editor = new() { Content = "Editor", Classes = { "accent" } };
    private readonly Button m_runtime = new() { Content = "Runtime" };
    private readonly Dictionary<string, TreeViewItem> m_links = new(StringComparer.Ordinal);
    private IReadOnlyList<EditorModuleInfo> m_rows = [];
    private bool m_runtimeView;
    private bool m_dirty = true;
    private long m_nextRead;

    internal AvaloniaEditorModules(
        Func<bool, IReadOnlyList<EditorModuleInfo>> read,
        Func<string?, Control?> configuration
    ) {
        m_read = read;
        m_configuration = configuration;
        RowDefinitions = new RowDefinitions("Auto,*");
        AutomationProperties.SetName(this, "Modules");
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,2*,Auto"), Margin = new Thickness(8, 4) };
        var refresh = new Button { Content = "Refresh" };
        m_editor.Click += (
            _,
            _
        ) => Switch(false);
        m_runtime.Click += (
            _,
            _
        ) => Switch(true);
        refresh.Click += (
            _,
            _
        ) => Reload();
        m_search.TextChanged += (
            _,
            _
        ) => Rebuild();
        SetColumn(m_runtime, 1);
        SetColumn(m_search, 3);
        SetColumn(refresh, 4);
        toolbar.Children.AddRange([m_editor, m_runtime, m_search, refresh]);
        Children.Add(toolbar);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,7,2*") };
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeDirection = GridResizeDirection.Columns,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext
        };
        var details = new ScrollViewer { Content = m_details };
        SetColumn(splitter, 1);
        SetColumn(details, 2);
        SetRow(body, 1);
        body.Children.AddRange([m_tree, splitter, details]);
        Children.Add(body);
        m_tree.SelectionChanged += (
            _,
            _
        ) => ShowDetails();
    }

    internal void Refresh()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null) return;
        if (Environment.TickCount64 < m_nextRead && !m_dirty) return;
        m_nextRead = Environment.TickCount64 + 500;
        IReadOnlyList<EditorModuleInfo> rows = m_read(m_runtimeView);
        if (!m_dirty
            && rows.Count == m_rows.Count
            && rows.Zip(m_rows).All(pair => (
                pair.First with { dependencies = pair.Second.dependencies } == pair.Second
                && pair.First.dependencies.SequenceEqual(pair.Second.dependencies)
            ))
        ) {
            return;
        }
        m_rows = rows;
        m_dirty = false;
        Rebuild();
    }

    internal void Switch(bool runtime)
    {
        m_runtimeView = runtime;
        m_editor.Classes.Set("accent", !runtime);
        m_runtime.Classes.Set("accent", runtime);
        m_search.PlaceholderText = runtime ? "Search modules and backends" : "Search modules and services";
        Reload();
    }

    private void Reload()
    {
        m_dirty = true;
        Refresh();
    }

    private void Rebuild()
    {
        string? selected = (m_tree.SelectedItem as TreeViewItem)?.Tag is EditorModuleInfo old ? old.id : null;
        m_tree.Items.Clear();
        m_links.Clear();
        string filter = m_search.Text?.Trim() ?? string.Empty;
        TreeViewItem? first = null;
        TreeViewItem? match = null;
        foreach (bool modules in new[] { true, false })
        {
            var group = new TreeViewItem { Header = modules ? "Modules" : m_runtimeView ? "Backends" : "Services", IsExpanded = true };
            m_tree.Items.Add(group);
            foreach (EditorModuleInfo row in m_rows.Where(row => row.isModule == modules).OrderBy(row => row.name, StringComparer.Ordinal))
            {
                string label = $"{row.name} {row.id} {row.source} {row.status} {row.typeName}";
                if (!label.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,2*,Auto,Auto"), ColumnSpacing = 8 };
                Grid title = EditorIcon.Label(
                    EditorIcon.Resolve(modules ? IconIDs.LAYER : IconIDs.SETTINGS),
                    row.name,
                    out TextBlock glyph
                );
                glyph.Classes.Add("editor-module-icon");
                header.Children.Add(title);
                AddLabel(row.id, 1, true);
                AddLabel(row.status, 2, false);
                AddLabel(row.source, 3, true);
                var item = new TreeViewItem { Header = header, Tag = row };
                AutomationProperties.SetName(item, label);
                ToolTip.SetTip(item, label);
                group.Items.Add(item);
                if (modules) m_links[row.id] = item;
                first ??= item;
                if (selected == row.id) match = item;

                void AddLabel(
                    string text,
                    int column,
                    bool secondary
                ) {
                    var value = new TextBlock
                    {
                        Text = text,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    if (secondary) value.Classes.Add("secondary");
                    SetColumn(value, column);
                    header.Children.Add(value);
                }
            }
        }
        m_tree.SelectedItem = match ?? first;
        if (first is null) ShowDetails();
    }

    private void ShowDetails()
    {
        m_configuration(null);
        m_details.Children.Clear();
        if (m_tree.SelectedItem is not TreeViewItem { Tag: EditorModuleInfo row }) return;
        m_details.Children.Add(new TextBlock { Text = row.name, FontWeight = FontWeight.SemiBold });
        AddField("ID", row.id);
        AddField("Type", row.typeName);
        AddField("Assembly", row.assembly);
        AddField("Source", row.source);
        AddField("Status", row.status);
        AddField("Lifetime", row.lifetime);
        if (!row.isModule) return;
        AddField("Start order", row.position == 0 ? "—" : row.position.ToString());
        AddLinks("Dependencies", row.dependencies);
        AddLinks("Dependents", m_rows.Where(other => other.dependencies.Contains(row.id)).Select(other => other.id));
        if (!m_runtimeView && row.status == "Started" && m_configuration(row.id) is { } editor)
        {
            m_details.Children.Add(new TextBlock { Text = "Configuration" });
            m_details.Children.Add(editor);
        }
    }

    private void AddField(
        string label,
        string value
    ) {
        var field = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*") };
        field.Children.Add(new TextBlock { Text = label, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap });
        var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        SetColumn(text, 1);
        field.Children.Add(text);
        m_details.Children.Add(field);
    }

    private void AddLinks(
        string label,
        IEnumerable<string> ids
    ) {
        var links = new WrapPanel();
        foreach (string id in ids)
        {
            var link = new Button { Content = id };
            link.Click += (
                _,
                _
            ) =>
            {
                m_search.Text = string.Empty;
                Rebuild();
                if (!m_links.TryGetValue(id, out TreeViewItem? target)) return;
                m_tree.SelectedItem = target;
                target.BringIntoView();
            };
            links.Children.Add(link);
        }
        AddField(label, links.Children.Count == 0 ? "None" : string.Empty);
        m_details.Children.Add(links);
    }
}
