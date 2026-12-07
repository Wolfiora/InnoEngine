using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Core.Graphs;
using Inno.Editor.Shaders;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphWindow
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
            AddInspectorText(GraphInspector, ShaderGraphNodes.IsNodeGraph(graph) ? "Reusable Shader Node" : "Shader Graph");
            AddInspectorText(GraphInspector, $"{graph.nodes.Count} nodes · {graph.edges.Count} connections", secondary: true);
            AddInspectorText(GraphInspector, "Select a node to inspect its ports.", secondary: true);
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
