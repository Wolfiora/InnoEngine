using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Execution;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    internal EditorActionAvailability QueryNodeCreation(
        AssetFileEntry entry,
        ShaderNodeCreation creation
    ) {
        if (!TryGet(entry, out ShaderDocument source) || source.readOnly)
        {
            return EditorActionAvailability.Unavailable("The Shader source is not open or is read-only.");
        }
        try
        {
            _ = PrepareNodeCreation(Read(source).document, creation);
            return EditorActionAvailability.available;
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or IOException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            return EditorActionAvailability.Unavailable(failure.Message);
        }
    }

    internal EditorActionResult CreateNode(EditorActionContext<AssetFileEntry, ShaderNodeCreation> action)
    {
        ShaderNodeCreation creation = action.argument;
        ShaderDocument source = Open(action.target);
        ShaderGraphSnapshot snapshot = Read(source);
        if (source.documentID != creation.documentID || snapshot.token != creation.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The Shader document changed after node creation was prepared.");
        }
        GraphDocument graph = PrepareNodeCreation(snapshot.document, creation);
        var edit = new ShaderGraphEdit
        {
            assignment = CaptureAssignment(source, graph, snapshot.token),
            name = "Create Shader Node"
        };
        EditorActionResult result = ApplyEdit(edit, action.operationID, action.cancellationToken);
        return result.succeeded
               ? EditorActionResult.SuccessWithValues(
                   new Dictionary<string, string> { ["nodeID"] = creation.nodeID },
                   EditorObjectReference.Capture(action.target)
               )
               : result;
    }

    private GraphDocument PrepareNodeCreation(
        GraphDocument graph,
        ShaderNodeCreation creation
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(creation.nodeID);
        ArgumentException.ThrowIfNullOrWhiteSpace(creation.definitionID);
        if (!float.IsFinite(creation.x) || !float.IsFinite(creation.y)
            || graph.FindNode(new GraphNodeID(creation.nodeID)) is not null
        ) {
            throw new ArgumentException("The node identity must be new and its position must be finite.");
        }
        if (!m_definitions.nodes.definitionIDs.Contains(creation.definitionID, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("The Shader node definition is unavailable.");
        }
        if (creation.stageID.Length != 0 && graph.FindNode(new GraphNodeID(creation.stageID)) is null)
        {
            throw new InvalidOperationException("The explicitly selected Shader stage no longer exists.");
        }
        if (creation.definitionID is ShaderGraphNodes.INPUT_DEFINITION_ID or ShaderGraphNodes.OUTPUT_DEFINITION_ID
            && graph.nodes.Any(node => node.definitionID == creation.definitionID)
        ) {
            throw new InvalidOperationException("This Shader interface node already exists.");
        }
        GraphEndpoint? output = Output(creation);
        ShaderNodePort? sourcePort = null;
        if (output is GraphEndpoint endpoint)
        {
            GraphNodeRecord sourceNode = graph.FindNode(endpoint.nodeID)
                                         ?? throw new InvalidOperationException("The source node no longer exists.");
            sourcePort = m_definitions.Describe(sourceNode).SingleOrDefault(
                port => port.id == endpoint.portID.value && port.direction == GraphPortDirection.Output
            ) ?? throw new InvalidOperationException("The selected output port no longer exists.");
        }
        GraphNodeRecord node = PrepareNode(graph, creation);
        ShaderNodePort? input = sourcePort is null ? null : m_definitions.Describe(node).FirstOrDefault(
            value => value.direction == GraphPortDirection.Input && value.type.IsEquivalentTo(sourcePort.type)
        );
        if (sourcePort is not null && input is null)
        {
            throw new InvalidOperationException("The node has no compatible input for the selected output.");
        }
        graph.AddNode(node);
        if (node.definitionID is ShaderGraphNodes.INPUT_DEFINITION_ID or ShaderGraphNodes.OUTPUT_DEFINITION_ID
            && !ShaderGraphNodes.IsNodeGraph(graph)
        ) {
            m_shaderGraphNodes.WriteSettings(graph, new ShaderGraphNodeSettings(), m_serialization, context);
        }
        if (node.definitionID == "inno.shader.stage-input")
        {
            graph = m_shaderGraphBindings.ChangeInput(
                graph,
                node.id,
                m_shaderGraphDocument.Read(node, "settings", new ShaderGraphInputSettings(), m_serialization, context),
                m_serialization,
                context
            );
        }
        if (input is not null && output is GraphEndpoint source)
        {
            graph.AddEdge(
                new GraphEdgeRecord(
                    new GraphEdgeID(Guid.NewGuid().ToString("N")),
                    source,
                    new GraphEndpoint(node.id, new GraphPortID(input.id))
                )
            );
        }
        return graph;
    }

    private GraphNodeRecord PrepareNode(
        GraphDocument graph,
        ShaderNodeCreation creation
    ) {
        GraphNodeID? stage = creation.stageID.Length == 0 ? null : new GraphNodeID(creation.stageID);
        var node = new GraphNodeRecord(
            new GraphNodeID(creation.nodeID),
            creation.definitionID
        ) { position = new GraphPosition(creation.x, creation.y) };
        if (stage is GraphNodeID id)
        {
            node.SetValue("stage", m_shaderGraphDocument.Encode(id.value, m_serialization, context));
        }
        if (creation.definitionID == "inno.shader.stage-input")
        {
            HashSet<string> names = graph.nodes.Where(static value => value.definitionID == "inno.shader.stage-input")
                .Select(value => m_shaderGraphDocument.Read(value, "settings", new ShaderGraphInputSettings(), m_serialization, context).id)
                .ToHashSet(StringComparer.Ordinal);
            string name = "parameter";
            for (int suffix = 2; names.Contains(name); suffix++)
            {
                name = "parameter" + suffix;
            }
            node.SetValue(
                "settings",
                m_shaderGraphDocument.Encode(new ShaderGraphInputSettings
                {
                    id = name,
                    kind = ShaderIrInputKind.Uniform,
                    type = new() { id = "float4" },
                    semantic = string.Empty
                }, m_serialization, context)
            );
        }
        else if (creation.definitionID == ShaderGraphNodes.INPUT_DEFINITION_ID)
        {
            node.SetValue(
                ShaderGraphDocument.SETTINGS_KEY,
                m_shaderGraphDocument.Encode(new ShaderGraphNodeInputSettings(), m_serialization, context)
            );
        }
        else if (creation.definitionID == ShaderGraphNodes.OUTPUT_DEFINITION_ID)
        {
            node.SetValue(
                ShaderGraphDocument.SETTINGS_KEY,
                m_shaderGraphDocument.Encode(new ShaderGraphNodeOutputSettings(), m_serialization, context)
            );
        }
        if (Output(creation) is GraphEndpoint source)
        {
            ShaderNodePort port = m_definitions.Describe(graph.FindNode(source.nodeID)!).Single(value => value.id == source.portID.value);
            node.SetValue("type", m_shaderGraphDocument.Encode(port.type.id, m_serialization, context));
            if (creation.definitionID == "inno.shader.reroute")
            {
                node.SetValue("valueType", m_shaderGraphDocument.Encode(ShaderGraphType.Capture(port.type), m_serialization, context));
            }
        }
        if (creation.sourceID != Guid.Empty)
        {
            if (!m_assets.TryGetInfo(creation.sourceID, out AssetInfo? info) || info is null)
            {
                throw new IOException("Referenced Shader authoring asset is unavailable.");
            }
            node.SetValue("sourceId", m_shaderGraphDocument.Encode(creation.sourceID, m_serialization, context));
            node.SetValue("sourcePath", m_shaderGraphDocument.Encode(info.assetPath.ToString(), m_serialization, context));
            if (creation.definitionID == "inno.shader.source")
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(creation.function);
                node.SetValue("function", m_shaderGraphDocument.Encode(creation.function, m_serialization, context));
            }
            else if (creation.definitionID == ShaderGraphNodes.CALL_DEFINITION_ID)
            {
                node.SetValue(
                    ShaderGraphNodes.INTERFACE_KEY,
                    m_shaderGraphDocument.Encode(m_definitions.LoadGraphNodeInterface(creation.sourceID), m_serialization, context)
                );
            }
        }
        return node;
    }

    private static GraphEndpoint? Output(ShaderNodeCreation creation)
    {
        if ((creation.outputNodeID.Length == 0) != (creation.outputPortID.Length == 0))
        {
            throw new ArgumentException("Connecting creation requires both an output node and port.");
        }
        return creation.outputNodeID.Length == 0 ? null : new GraphEndpoint(
            new GraphNodeID(creation.outputNodeID),
            new GraphPortID(creation.outputPortID)
        );
    }
}
