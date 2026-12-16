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
    private readonly Action<string?> m_select;
    private readonly TreeView m_tree = new();
    private readonly TextBox m_search = new() { PlaceholderText = "Search modules and services" };
    private readonly ComboBox m_scope = new() { ItemsSource = new[] { "Editor", "Runtime", "Host" }, SelectedIndex = 0 };
    private readonly Dictionary<string, TreeViewItem> m_items = new(StringComparer.Ordinal);
    private IReadOnlyList<EditorModuleInfo> m_rows = [];
    private string? m_selection;
    private bool m_updating;
    private bool m_dirty = true;
    private long m_nextRead;

    internal AvaloniaEditorModules(
        Func<bool, IReadOnlyList<EditorModuleInfo>> read,
        Action<string?> select
    ) {
        m_read = read;
        m_select = select;
        RowDefinitions = new RowDefinitions("Auto,*");
        AutomationProperties.SetName(this, "Modules");
        AutomationProperties.SetName(m_scope, "Module scope");
        AutomationProperties.SetName(m_search, "Search modules and host objects");
        var toolbar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(6, 2),
            ColumnSpacing = 2
        };
        var refresh = new Button { Content = "Refresh", Classes = { "toolbar" } };
        SetColumn(m_search, 1);
        SetColumn(refresh, 2);
        toolbar.Children.AddRange([m_scope, m_search, refresh]);
        ScrollViewer.SetHorizontalScrollBarVisibility(m_tree, ScrollBarVisibility.Disabled);
        SetRow(m_tree, 1);
        Children.AddRange([toolbar, m_tree]);
        m_scope.SelectionChanged += (
            _,
            _
        ) =>
        {
            m_search.PlaceholderText = runtimeView ? "Search modules and backends" : "Search modules and services";
            m_search.Clear();
            m_rows = [];
            Rebuild();
            m_dirty = true;
        };
        refresh.Click += (
            _,
            _
        ) => m_dirty = true;
        m_search.TextChanged += (
            _,
            _
        ) => Rebuild();
        m_tree.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (m_updating) return;
            if (m_tree.SelectedItem is TreeViewItem { Tag: string key })
            {
                m_select(key);
            }
            else if (m_selection is not null)
            {
                m_select(null);
            }
        };
    }

    internal bool runtimeView => m_scope.SelectedIndex > 0;

    internal string KeyFor(EditorModuleInfo row)
    {
        string scope = runtimeView ? selectedOwner.ToLowerInvariant() : "editor";
        string kind = row.isModule ? "module" : "service";
        return $"{ModulesPanel.SELECTION_PREFIX}{scope}/{kind}/{row.id}";
    }

    internal IReadOnlyList<EditorModuleInfo> Read()
        => runtimeView ? m_read(true).Where(row => row.owner == selectedOwner).ToArray() : m_read(false);

    internal bool Contains(string key) => m_rows.Any(row => KeyFor(row) == key);

    internal void Navigate(string key)
    {
        if (!Read().Any(row => KeyFor(row) == key)) return;
        m_search.Clear();
        Rebuild();
        m_select(key);
        if (m_items.TryGetValue(key, out TreeViewItem? item)) item.BringIntoView();
    }

    internal bool Refresh(
        string? selected,
        bool locked
    ) {
        if (selected != m_selection)
        {
            m_selection = selected;
            m_nextRead = 0;
            SyncSelection();
        }
        if (selected is null && !locked && (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)) return false;
        if (Environment.TickCount64 < m_nextRead && !m_dirty) return false;
        m_nextRead = Environment.TickCount64 + 500;
        IReadOnlyList<EditorModuleInfo> rows = Read();
        if (!m_dirty
            && rows.Count == m_rows.Count
            && rows.Zip(m_rows).All(pair => (
                pair.First with { dependencies = pair.Second.dependencies } == pair.Second
                && pair.First.dependencies.SequenceEqual(pair.Second.dependencies)
            ))
        ) {
            return false;
        }
        m_rows = rows;
        m_dirty = false;
        Rebuild();
        return true;
    }

    private string selectedOwner => m_scope.SelectedIndex == 2 ? "Host" : "Session";

    private void SyncSelection()
    {
        m_updating = true;
        m_tree.SelectedItem = m_selection is null ? null : m_items.GetValueOrDefault(m_selection);
        m_updating = false;
    }

    private void Rebuild()
    {
        m_updating = true;
        m_tree.Items.Clear();
        m_items.Clear();
        string filter = m_search.Text?.Trim() ?? string.Empty;
        foreach (bool modules in new[] { true, false })
        {
            var group = new TreeViewItem { Header = modules ? "Modules" : runtimeView ? "Backends" : "Services", IsExpanded = true };
            m_tree.Items.Add(group);
            foreach (EditorModuleInfo row in m_rows.Where(row => row.isModule == modules).OrderBy(row => row.name, StringComparer.Ordinal))
            {
                string label = $"{row.name} {row.id} {row.source} {row.status} {row.typeName}";
                if (!label.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,2*,Auto,Auto"), ColumnSpacing = 8 };
                Grid title = EditorIcon.Label(EditorIcon.Resolve(IconIDs.SETTINGS), row.name, out TextBlock glyph);
                glyph.Classes.Add("editor-module-icon");
                header.Children.Add(title);
                AddLabel(row.id, 1, true);
                AddLabel(row.status, 2, false);
                AddLabel(row.source, 3, true);
                string key = KeyFor(row);
                var item = new TreeViewItem { Header = header, Tag = key };
                AutomationProperties.SetName(item, label);
                ToolTip.SetTip(item, label);
                group.Items.Add(item);
                m_items[key] = item;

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
        SyncSelection();
    }
}
