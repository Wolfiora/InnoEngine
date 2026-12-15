using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Annotations;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaEditorModules : TreeView
{
    private readonly IEditorInteractionHost m_interactions;
    private readonly TreeViewItem m_builtIn = CreateFolder("Built-in", expanded: false);
    private readonly TreeViewItem m_project = CreateFolder("Project");
    private readonly TreeViewItem m_plugins = CreateFolder("Plugins");
    private readonly Dictionary<string, TreeViewItem> m_pluginFolders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TreeViewItem> m_items = new(StringComparer.Ordinal);
    private (string id, string name, bool isBuiltIn, string? pluginID)[]? m_modules;
    private ulong m_selectionVersion;
    private bool m_refreshing;

    internal AvaloniaEditorModules(
        IEditorInteractionHost interactions,
        Action<Action> enqueue
    ) {
        m_interactions = interactions;
        Classes.Add("editor-module-tree");
        AutomationProperties.SetName(this, "Editor Modules");
        Items.Add(m_builtIn);
        Items.Add(m_project);
        Items.Add(m_plugins);
        SelectionChanged += (
            _,
            _
        ) =>
        {
            if (!m_refreshing && SelectedItem is TreeViewItem { Tag: string id })
            {
                string selection = EditorModulesPanel.SELECTION_PREFIX + id;
                enqueue(() => m_interactions.SetSelection(selection));
            }
        };
    }

    /// <summary>
    /// Updates the selection only when the event targets a module row.
    /// </summary>
    /// <param name="container">
    /// The tree container associated with the event.
    /// </param>
    /// <param name="eventArgs">
    /// The routed input event.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the tree handles the selection update.
    /// </returns>
    public override bool UpdateSelectionFromEvent(
        Control container,
        RoutedEventArgs eventArgs
    ) => container is TreeViewItem { Tag: string } && base.UpdateSelectionFromEvent(container, eventArgs);

    /// <inheritdoc/>
    protected override Type StyleKeyOverride => typeof(TreeView);

    /// <inheritdoc/>
    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        if (GetContainerFromEventSource(e.Source!) is TreeViewItem { Tag: string })
        {
            base.OnGotFocus(e);
        }
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (SelectedItem is null && e.Key is Key.Up or Key.Down)
        {
            IEnumerable<TreeViewItem> rows = VisibleModuleRows(Items.OfType<TreeViewItem>());
            TreeViewItem? row = e.Key == Key.Down ? rows.FirstOrDefault() : rows.LastOrDefault();
            e.Handled = row?.Focus(NavigationMethod.Directional) == true;
            return;
        }
        base.OnKeyDown(e);
    }

    internal void Refresh()
    {
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is null)
        {
            return;
        }
        (string id, string name, bool isBuiltIn, string? pluginID)[] current = m_interactions.GetModuleDeclarations()
            .Where(module => (
                !module.isBuiltIn
                || module.pluginID is not null
                || m_interactions.FindModule(module.id)?.GetType().IsVisible == true
            ))
            .OrderBy(static module => module.pluginID, StringComparer.Ordinal)
            .ThenBy(static module => module.name, StringComparer.Ordinal)
            .ThenBy(static module => module.id, StringComparer.Ordinal)
            .ToArray();
        bool modulesChanged = m_modules is null || !m_modules.SequenceEqual(current);
        ulong selectionVersion = m_interactions.selection.version;
        if (!modulesChanged && m_selectionVersion == selectionVersion)
        {
            return;
        }
        m_refreshing = true;
        try
        {
            if (modulesChanged)
            {
                RebuildRows(current);
                m_modules = current;
            }
            m_selectionVersion = selectionVersion;
            SelectedItem = m_interactions.selection.selectedTarget is string target
                           && target.StartsWith(EditorModulesPanel.SELECTION_PREFIX, StringComparison.Ordinal)
                           ? m_items.GetValueOrDefault(target[EditorModulesPanel.SELECTION_PREFIX.Length..])
                           : null;
        }
        finally
        {
            m_refreshing = false;
        }
    }

    private void RebuildRows((string id, string name, bool isBuiltIn, string? pluginID)[] modules)
    {
        var previousFolders = new Dictionary<string, TreeViewItem>(m_pluginFolders, StringComparer.Ordinal);
        m_pluginFolders.Clear();
        m_builtIn.Items.Clear();
        m_project.Items.Clear();
        m_plugins.Items.Clear();
        m_items.Clear();
        foreach ((string id, string name, bool isBuiltIn, string? pluginID) in modules)
        {
            TreeViewItem group;
            if (pluginID is not null)
            {
                if (!m_pluginFolders.TryGetValue(pluginID, out group!))
                {
                    group = CreateFolder(pluginID);
                    group.IsExpanded = !previousFolders.TryGetValue(pluginID, out TreeViewItem? previous) || previous.IsExpanded;
                    ToolTip.SetTip(group, pluginID);
                    m_pluginFolders.Add(pluginID, group);
                    m_plugins.Items.Add(group);
                }
            }
            else
            {
                group = isBuiltIn ? m_builtIn : m_project;
            }
            Grid label = EditorIcon.Label(EditorIcon.Resolve(IconIDs.SETTINGS), name, out TextBlock glyph);
            glyph.Classes.Add("editor-module-icon");
            var row = new TreeViewItem { Header = label, Tag = id };
            string description = $"{name} ({id})";
            AutomationProperties.SetName(row, description);
            ToolTip.SetTip(label, description);
            group.Items.Add(row);
            m_items.Add(id, row);
        }
    }

    private static TreeViewItem CreateFolder(
        string label,
        bool expanded = true
    ) => new()
    {
        Header = new TextBlock
        {
            Text = label,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        },
        IsExpanded = expanded
    };

    private static IEnumerable<TreeViewItem> VisibleModuleRows(IEnumerable<TreeViewItem> nodes)
    {
        foreach (TreeViewItem node in nodes)
        {
            if (node.Tag is string)
            {
                yield return node;
            }
            else if (node.IsExpanded)
            {
                foreach (TreeViewItem row in VisibleModuleRows(node.Items.OfType<TreeViewItem>()))
                {
                    yield return row;
                }
            }
        }
    }
}
