using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private readonly Flyout m_nodeTypeFlyout;
    private NodeTypeChoice[] m_nodeTypes = [];
    private NodeTypeChoice? m_selectedNodeType;

    private void ConfigureNodeTypePicker()
    {
        NodeTypeResults.ItemTemplate = new FuncDataTemplate<NodeTypeChoice>(static (
            choice,
            _
        ) => new TextBlock { Text = choice?.title, TextTrimming = TextTrimming.CharacterEllipsis });
        m_nodeTypeFlyout.Opening += (
            _,
            _
        ) =>
        {
            NodeTypeSearch.Text = string.Empty;
            FilterNodeTypes();
        };
        m_nodeTypeFlyout.Opened += (
            _,
            _
        ) => NodeTypeSearch.Focus();
        NodeTypeSearch.TextChanged += (
            _,
            _
        ) => FilterNodeTypes();
        NodeTypePicker.AddHandler(KeyDownEvent, OnNodeTypePickerKeyDown, RoutingStrategies.Tunnel);
        NodeTypeResults.Tapped += (
            _,
            args
        ) =>
        {
            ListBoxItem? item = (args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
            if (item?.DataContext is NodeTypeChoice choice)
            {
                SelectNodeType(choice);
                m_nodeTypeFlyout.Hide();
            }
        };
    }

    private void RefreshNodeTypes(IReadOnlyList<string> definitions)
    {
        if (m_nodeTypes.Select(static choice => choice.id).SequenceEqual(definitions))
        {
            return;
        }
        string? selected = m_selectedNodeType?.id;
        m_nodeTypes = definitions.Select(static id => new NodeTypeChoice(id, NodeTitle(id))).ToArray();
        SelectNodeType(Array.Find(m_nodeTypes, choice => choice.id == selected));
        FilterNodeTypes();
    }

    private void FilterNodeTypes()
    {
        string query = NodeTypeSearch.Text?.Trim() ?? string.Empty;
        NodeTypeChoice[] matches = m_nodeTypes
            .Where(
                choice => (
                    choice.title.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || choice.id.Contains(query, StringComparison.OrdinalIgnoreCase)
                )
            )
            .ToArray();
        NodeTypeResults.ItemsSource = matches;
        NodeTypeResults.SelectedItem = matches.Contains(m_selectedNodeType) ? m_selectedNodeType : null;
        NodeTypeResults.IsVisible = matches.Length != 0;
        NoNodeTypeResults.IsVisible = matches.Length == 0;
    }

    private void OnNodeTypePickerKeyDown(
        object? sender,
        KeyEventArgs args
    ) {
        if (args.Key == Key.Escape)
        {
            m_nodeTypeFlyout.Hide();
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
        {
            if ((NodeTypeResults.SelectedItem ?? NodeTypeResults.Items.FirstOrDefault()) is NodeTypeChoice choice)
            {
                SelectNodeType(choice);
                m_nodeTypeFlyout.Hide();
            }
            args.Handled = true;
        }
        else if (args.Key == Key.Down && NodeTypeSearch.IsFocused && NodeTypeResults.ItemCount != 0)
        {
            if (NodeTypeResults.SelectedIndex < 0)
            {
                NodeTypeResults.SelectedIndex = 0;
            }
            Control? row = NodeTypeResults.ContainerFromIndex(NodeTypeResults.SelectedIndex);
            (row ?? NodeTypeResults).Focus(NavigationMethod.Directional);
            args.Handled = true;
        }
    }

    private void SelectNodeType(NodeTypeChoice? choice)
    {
        m_selectedNodeType = choice;
        NodeTypeLabel.Text = choice?.title ?? "Node type";
    }

    private sealed record NodeTypeChoice(
        string id,
        string title
    );
}
