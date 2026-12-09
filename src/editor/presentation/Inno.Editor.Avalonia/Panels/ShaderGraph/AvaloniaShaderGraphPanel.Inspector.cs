using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private void RefreshInspector()
    {
        GraphInspector.Children.Clear();
        if (m_snapshot is not { isAvailable: true } snapshot || m_inspection is not { } inspection)
        {
            AddInspectorText(GraphInspector, "Shader source is unavailable.", secondary: true);
            return;
        }

        GraphDocument graph = snapshot.document;
        if (Canvas.selectedEdge is { } edgeID && graph.edges.FirstOrDefault(edge => edge.id == edgeID) is { } connection)
        {
            AddInspectorText(GraphInspector, "Connection");
            AddInspectorText(GraphInspector, "From · " + DescribeEndpoint(graph, connection.output), secondary: true);
            AddInspectorText(GraphInspector, "To · " + DescribeEndpoint(graph, connection.input), secondary: true);
            return;
        }

        if (Canvas.selectedNodes.Count == 0)
        {
            AddGraphSettings(snapshot);
            return;
        }

        var missingPorts = new HashSet<GraphEndpoint>(inspection.missingPorts);
        foreach (GraphNodeID nodeID in Canvas.selectedNodes)
        {
            if (graph.FindNode(nodeID) is not { } node)
            {
                continue;
            }

            var content = new StackPanel { Spacing = 4 };
            AddInspectorText(content, NodeTitle(node.definitionID));
            if (inspection.nodeErrors.TryGetValue(node.id, out string? error))
            {
                AddInspectorText(content, error, secondary: true);
            }
            else if (Canvas.selectedNodes.Count == 1
                     && m_interactions.TryGetModule(out ShaderDocuments? documents)
                     && documents is not null
            ) {
                AddNodeProperties(content, documents, node);
            }
            if (inspection.ports.TryGetValue(node.id, out IReadOnlyList<ShaderNodePort>? ports))
            {
                foreach (ShaderNodePort port in ports)
                {
                    var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
                    string direction = port.direction == GraphPortDirection.Input ? "Input" : "Output";
                    string availability = missingPorts.Contains(endpoint) ? " · Unavailable" : string.Empty;
                    AddInspectorText(content, $"{direction} · {port.id} · {port.type.id}{availability}", secondary: true);
                }
            }
            GraphInspector.Children.Add(content);
        }
    }

    private void AddGraphSettings(ShaderGraphSnapshot snapshot)
    {
        GraphDocument graph = snapshot.document;
        bool nodeGraph = ShaderGraphNodes.IsNodeGraph(graph);
        AddInspectorText(GraphInspector, nodeGraph ? "Reusable Shader Node" : "Shader Graph");
        AddInspectorText(GraphInspector, $"{graph.nodes.Count} nodes · {graph.edges.Count} connections", secondary: true);
        if (nodeGraph)
        {
            AddInspectorText(GraphInspector, "Select a node to inspect its ports.", secondary: true);
            return;
        }
        if (!m_interactions.TryGetModule(out ShaderDocuments? documents) || documents is null)
        {
            return;
        }

        try
        {
            (string name, string targetID) = documents.ReadGraphSettings(graph);
            AddGraphName(snapshot, name);
            if (m_interactions.TryGetModule(out ShaderGraphDefinitions? definitions) && definitions is not null)
            {
                AddGraphTarget(targetID, definitions.targets.ids);
            }
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            AddInspectorText(GraphInspector, failure.Message, secondary: true);
        }
    }

    private void AddGraphName(
        ShaderGraphSnapshot snapshot,
        string name
    ) {
        var input = new TextBox
        {
            Classes = { "inspector-input" },
            Text = name,
            IsReadOnly = !Canvas.canEdit
        };
        var error = new TextBlock
        {
            Classes = { "inspector-validation" },
            Text = "Enter a Shader name.",
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false
        };
        string submitted = name;
        input.TextChanged += (
            _,
            _
        ) => ShowError(string.IsNullOrWhiteSpace(input.Text));
        input.LostFocus += (
            _,
            _
        ) =>
        {
            if (!Commit())
            {
                input.Text = submitted;
            }
        };
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                Commit();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                input.Text = submitted;
                args.Handled = true;
            }
        };
        AddGraphSetting("Name", input);
        GraphInspector.Children.Add(error);

        bool Commit()
        {
            if (input.IsReadOnly || !ReferenceEquals(m_snapshot, snapshot) || input.Text == submitted)
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                ShowError(true);
                return false;
            }
            string value = input.Text;
            submitted = value;
            QueueEdit("Rename Shader", (
                documents,
                graph
            ) => documents.WriteGraphName(graph, value));
            return true;
        }

        void ShowError(bool visible)
        {
            input.Classes.Set("invalid", visible);
            error.IsVisible = visible;
            AutomationProperties.SetHelpText(input, visible ? error.Text : null);
        }
    }

    private void AddGraphTarget(
        string current,
        IReadOnlyList<string> targetIDs
    ) {
        ComboBoxItem[] options =
        [
            new ComboBoxItem { Content = "Explicit Stages", Tag = string.Empty },
            .. targetIDs.Select(static id => new ComboBoxItem { Content = id, Tag = id })
        ];
        var choice = new ComboBox
        {
            Classes = { "inspector-input" },
            ItemsSource = options,
            SelectedItem = options.FirstOrDefault(option => Equals(option.Tag, current)),
            PlaceholderText = current,
            IsEnabled = Canvas.canEdit
        };
        ToolTip.SetTip(choice, choice.SelectedItem is ComboBoxItem selectedOption ? selectedOption.Content : current);
        choice.SelectionChanged += (
            _,
            _
        ) =>
        {
            if ((choice.SelectedItem as ComboBoxItem)?.Tag is string selected && selected != current)
            {
                QueueEdit("Change Shader Target", (
                    documents,
                    graph
                ) => documents.WriteGraphTarget(graph, selected));
            }
        };
        AddGraphSetting("Target", choice);
    }

    private void AddGraphSetting(
        string name,
        Control input
    ) {
        var label = new TextBlock
        {
            Classes = { "secondary" },
            Text = name,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 4 };
        AutomationProperties.SetName(input, name);
        Grid.SetColumn(input, 1);
        row.Children.Add(label);
        row.Children.Add(input);
        GraphInspector.Children.Add(row);
    }

    private static string DescribeEndpoint(
        GraphDocument graph,
        GraphEndpoint endpoint
    ) => graph.FindNode(endpoint.nodeID) is { } node
         ? NodeTitle(node.definitionID) + " · " + endpoint.portID.value
         : endpoint.portID.value;

    private static void AddInspectorText(
        StackPanel content,
        string text,
        bool secondary = false
    ) {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        if (secondary)
        {
            label.Classes.Add("secondary");
        }
        content.Children.Add(label);
    }
}
