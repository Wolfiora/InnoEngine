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
using Inno.Core.Collections;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private readonly Flyout m_nodeTypeFlyout;
    private NodeTypeChoice[] m_nodeTypes = [];
    private GraphPosition m_nodeInsertion;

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
                QueueNode(choice.id, m_nodeInsertion);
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
        m_nodeTypes = definitions.Select(id => new NodeTypeChoice(id, m_nodeLabels.NodeTitle(id))).ToArray();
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
        NodeTypeResults.SelectedIndex = matches.Length == 0 ? -1 : 0;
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
                QueueNode(choice.id, m_nodeInsertion);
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

    private sealed record NodeTypeChoice(
        string id,
        string title
    );
}
