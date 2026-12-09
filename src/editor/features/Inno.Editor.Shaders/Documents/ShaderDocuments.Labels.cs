using System;
using System.Collections.Generic;
using System.IO;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Describes the authored interface of a detached graph without modifying it or resolving extension instances.
    /// </summary>
    /// <param name="graph">
    /// A graph from the current Shader document snapshot.
    /// </param>
    /// <returns>
    /// Neutral labels for the declarations that can be read. Unavailable declarations retain their ordinary graph labels.
    /// </returns>
    [ScriptingApiIgnore]
    public ShaderGraphLabels ReadLabels(GraphDocument graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ShaderPropertyDefinition[] properties = [];
        if (graph.metadata.ContainsKey(ShaderGraphDocument.DEFINITION_KEY))
        {
            try
            {
                properties = ShaderGraphDocument.ReadDefinition(graph, m_serialization, context).properties ?? [];
            }
            catch (Exception exception) when (IsUnavailableLabel(exception))
            {
                // Keep malformed interfaces visible through the ordinary graph labels and diagnostics.
            }
        }
        var propertyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (ShaderPropertyDefinition property in properties)
        {
            if (property.id.isValid && !string.IsNullOrWhiteSpace(property.displayName))
            {
                propertyNames.TryAdd(property.id.value, property.displayName);
            }
        }

        Dictionary<GraphNodeID, string> titles = [];
        Dictionary<GraphEndpoint, string> ports = [];
        foreach (GraphNodeRecord node in graph.nodes)
        {
            try
            {
                switch (node.definitionID)
                {
                    case ShaderGraphDocument.OUTPUT_DEFINITION_ID:
                        ReadOutputLabels(node);
                        break;
                    case "inno.shader.stage-input":
                        if (ReadNodeValue<ShaderGraphInputSettings?>(node, ShaderGraphDocument.SETTINGS_KEY, null) is { } input)
                        {
                            string title = InputLabel(input, propertyNames);
                            if (!string.IsNullOrWhiteSpace(title))
                            {
                                titles.Add(node.id, title);
                            }
                        }
                        break;
                    case "inno.shader.source":
                        string function = ReadNodeValue(node, "function", string.Empty);
                        if (!string.IsNullOrWhiteSpace(function))
                        {
                            titles.Add(node.id, function);
                        }
                        break;
                    case ShaderGraphNodes.CALL_DEFINITION_ID:
                        ShaderGraphNodeInterface? graphInterface = ReadNodeValue<ShaderGraphNodeInterface?>(
                            node,
                            ShaderGraphNodes.INTERFACE_KEY,
                            null
                        );
                        if (!string.IsNullOrWhiteSpace(graphInterface?.displayName))
                        {
                            titles.Add(node.id, graphInterface.displayName);
                        }
                        break;
                }
            }
            catch (Exception exception) when (IsUnavailableLabel(exception))
            {
                // A damaged node can still be selected and repaired.
            }
        }
        return new ShaderGraphLabels(titles, ports);

        void ReadOutputLabels(GraphNodeRecord node)
        {
            ShaderGraphStageSettings? settings = ReadNodeValue<ShaderGraphStageSettings?>(
                node,
                ShaderGraphDocument.SETTINGS_KEY,
                null
            );
            if (settings is null)
            {
                return;
            }
            if (settings.stage != ShaderStage.None && Enum.IsDefined(settings.stage))
            {
                titles.Add(node.id, $"{settings.stage} Output");
            }
            foreach (ShaderGraphOutput output in settings.outputs ?? [])
            {
                if (string.IsNullOrWhiteSpace(output.id))
                {
                    continue;
                }
                string label = output.kind switch
                {
                    ShaderIrOutputKind.ClipPosition => "Clip Position",
                    ShaderIrOutputKind.Color => FormattableString.Invariant($"Color {output.location}"),
                    ShaderIrOutputKind.Depth => "Depth",
                    ShaderIrOutputKind.Varying when !string.IsNullOrWhiteSpace(output.semantic)
                        => FormatInterfaceName(output.semantic),
                    _ => FormatInterfaceName(output.id)
                };
                ports.TryAdd(new GraphEndpoint(node.id, new GraphPortID(output.id)), label);
            }
        }
    }

    private static string InputLabel(
        ShaderGraphInputSettings input,
        IReadOnlyDictionary<string, string> properties
    ) {
        if (input.kind is ShaderIrInputKind.Uniform or ShaderIrInputKind.SampledTexture or ShaderIrInputKind.Storage
            && !string.IsNullOrWhiteSpace(input.id)
            && properties.TryGetValue(input.id, out string? property)
        ) {
            return property;
        }
        if (input.kind is ShaderIrInputKind.VertexAttribute or ShaderIrInputKind.Varying or ShaderIrInputKind.Builtin
            && !string.IsNullOrWhiteSpace(input.semantic)
        ) {
            return FormatInterfaceName(input.semantic);
        }
        return FormatInterfaceName(input.id);
    }

    private static string FormatInterfaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }
        string label = name.Replace('_', ' ').Replace('-', ' ').Trim();
        return label.Length == 0 ? name : char.ToUpperInvariant(label[0]) + label[1..];
    }

    private static bool IsUnavailableLabel(Exception failure)
        => (failure is InvalidOperationException or ArgumentException or FormatException or InvalidDataException)
           && RetirementPendingException.Find(failure) is null;
}
