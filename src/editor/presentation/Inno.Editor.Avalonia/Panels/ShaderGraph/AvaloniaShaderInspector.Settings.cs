using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Assets;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderInspector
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
        _ = m_interactions.TryGetModule(out ShaderDocuments? documents);
        if (m_target?.edge is { } edgeID)
        {
            if (graph.edges.FirstOrDefault(edge => edge.id == edgeID) is { } connection)
            {
                AddSectionTitle(GraphInspector, "Connection");
                ShaderGraphLabels? labels = documents?.ReadLabels(graph, inspection);
                AddInspectorText(GraphInspector, "From · " + DescribeEndpoint(graph, connection.output, labels), secondary: true);
                AddInspectorText(GraphInspector, "To · " + DescribeEndpoint(graph, connection.input, labels), secondary: true);
            }
            else
            {
                AddInspectorText(GraphInspector, "The selected connection is unavailable.", secondary: true);
            }
            return;
        }

        IReadOnlyList<GraphNodeID> nodes = m_target?.selection.nodes ?? [];
        if (nodes.Count == 0)
        {
            AddGraphSettings(snapshot);
            return;
        }

        ShaderGraphLabels? nodeLabels = documents?.ReadLabels(graph, inspection);
        var missingPorts = new HashSet<GraphEndpoint>(inspection.missingPorts);
        foreach (GraphNodeID nodeID in nodes)
        {
            if (graph.FindNode(nodeID) is not { } node)
            {
                AddInspectorText(GraphInspector, "A selected node is unavailable.", secondary: true);
                continue;
            }

            var content = new StackPanel { Spacing = 6 };
            string title = nodeLabels?.titles.GetValueOrDefault(node.id) ?? AvaloniaShaderGraphPanel.NodeTitle(node.definitionID);
            AddSectionTitle(content, title);
            if (nodes.Count == 1 && documents is not null && documents.TryGetSourceFunctionFile(node, out AssetFileEntry entry))
            {
                AddSourceFunction(content, node, entry);
            }
            if (inspection.nodeErrors.TryGetValue(node.id, out string? error))
            {
                AddInspectorText(content, error, secondary: true);
            }
            else if (nodes.Count == 1 && documents is not null)
            {
                AddComputeSettings(content, documents, graph, node);
                var fields = new AvaloniaShaderNodeFields(m_canEdit, false, () => ReferenceEquals(m_snapshot, snapshot), QueueEdit);
                fields.Add(content, documents, graph, node);
            }
            if (inspection.ports.TryGetValue(node.id, out IReadOnlyList<ShaderNodePort>? ports))
            {
                foreach (ShaderNodePort port in ports)
                {
                    var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
                    bool isInput = port.direction == GraphPortDirection.Input;
                    string direction = isInput ? port.required ? "Required input" : "Input" : "Output";
                    string availability = missingPorts.Contains(endpoint) ? " · Unavailable" : string.Empty;
                    string? semantic = nodeLabels?.ports.GetValueOrDefault(endpoint);
                    string displayPort = semantic is null || semantic == port.id ? port.id : $"{semantic} ({port.id})";
                    AddInspectorText(content, $"{direction} · {displayPort} · {port.type.id}{availability}", secondary: true);
                    if (isInput && availability.Length == 0)
                    {
                        GraphEdgeRecord? source = graph.edges.FirstOrDefault(edge => edge.input == endpoint);
                        string status = source is not null
                                        ? "From · " + DescribeEndpoint(graph, source.output, nodeLabels)
                                        : port.required ? "Not connected · No default" : "Not connected";
                        AddInspectorText(content, status, secondary: true);
                    }
                }
            }
            GraphInspector.Children.Add(content);
        }
    }

    private void AddComputeSettings(
        StackPanel content,
        ShaderDocuments documents,
        GraphDocument graph,
        GraphNodeRecord node
    ) {
        try
        {
            if (node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            {
                if (documents.ReadNodeValue<ShaderGraphStageSettings?>(node, ShaderGraphDocument.SETTINGS_KEY, null)
                    is { stage: ShaderStage.Compute } stage
                ) {
                    AddInspectorText(content, $"Workgroup · {stage.threadsX} × {stage.threadsY} × {stage.threadsZ}", secondary: true);
                }
                return;
            }
            if (node.definitionID != "inno.shader.stage-input")
            {
                return;
            }
            string owner = documents.ReadNodeValue(node, ShaderGraphDocument.STAGE_KEY, string.Empty);
            if (string.IsNullOrWhiteSpace(owner)
                || graph.FindNode(new GraphNodeID(owner)) is not { definitionID: ShaderGraphDocument.OUTPUT_DEFINITION_ID } output
                || documents.ReadNodeValue<ShaderGraphStageSettings?>(output, ShaderGraphDocument.SETTINGS_KEY, null)
                    is not { stage: ShaderStage.Compute }
                || documents.ReadNodeValue<ShaderGraphInputSettings?>(node, ShaderGraphDocument.SETTINGS_KEY, null) is not { } input
            ) {
                return;
            }
            ShaderIrStageInput binding = input.CreateBinding();
            string access = binding.type.storage is { } storage ? $" · {storage.access}" : string.Empty;
            AddInspectorText(content, $"Binding · {binding.id} · {binding.kind} · {binding.type.id}{access}", secondary: true);
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            AddInspectorText(content, failure.Message, secondary: true);
        }
    }

    private void AddSourceFunction(
        StackPanel content,
        GraphNodeRecord node,
        AssetFileEntry entry
    ) {
        AddInspectorText(content, entry.assetPath.ToString(), secondary: true);
        var open = new Button { Content = entry.isReadOnly ? "Open Source Folder" : "Open Source File" };
        var status = new TextBlock { Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        open.Click += async (
            _,
            _
        ) => await OpenSourceFunctionAsync(node, status);
        content.Children.Add(open);
        content.Children.Add(status);
    }

    private async Task OpenSourceFunctionAsync(
        GraphNodeRecord node,
        TextBlock status
    ) {
        status.IsVisible = false;
        if (!m_interactions.TryGetModule(out ShaderDocuments? documents) || documents is null
            || !documents.TryGetSourceFunctionFile(node, out AssetFileEntry entry)
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || assets.pipeline.sourceMounts.FirstOrDefault(mount => mount.id == entry.source) is not { } source
            || TopLevel.GetTopLevel(this)?.Launcher is not { } launcher
        ) {
            status.Text = "The ShaderSource file is unavailable.";
            status.IsVisible = true;
            return;
        }
        try
        {
            var file = new FileInfo(source.Resolve(entry.assetPath.localPath));
            if (!entry.isReadOnly && await launcher.LaunchFileInfoAsync(file))
            {
                return;
            }
            bool openedFolder = file.Directory is { } folder && await launcher.LaunchDirectoryInfoAsync(folder);
            if (!entry.isReadOnly || !openedFolder)
            {
                status.Text = openedFolder
                              ? "No associated editor opened the file. Open it from the source folder."
                              : "Could not open the ShaderSource file or folder.";
                status.IsVisible = true;
            }
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException || IsPreviewFailure(failure))
        {
            status.Text = failure.Message;
            status.IsVisible = true;
        }
    }

    private void AddGraphSettings(ShaderGraphSnapshot snapshot)
    {
        GraphDocument graph = snapshot.document;
        bool nodeGraph = ShaderGraphNodes.IsNodeGraph(graph);
        AddSectionTitle(GraphInspector, nodeGraph ? "Reusable Shader Node" : "Graph Settings");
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
            IsReadOnly = !m_canEdit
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
            IsEnabled = m_canEdit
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
        GraphEndpoint endpoint,
        ShaderGraphLabels? labels
    ) {
        string port = labels?.ports.GetValueOrDefault(endpoint) ?? endpoint.portID.value;
        return graph.FindNode(endpoint.nodeID) is { } node
               ? $"{labels?.titles.GetValueOrDefault(node.id) ?? AvaloniaShaderGraphPanel.NodeTitle(node.definitionID)} · {port}"
               : port;
    }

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

    private static void AddSectionTitle(
        StackPanel content,
        string title
    ) => content.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
}
