using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal GraphNodeRecord PrepareNode(
        Draft draft,
        ShaderNodeCreation creation
    ) {
        GraphDocument graph = documents.Controller(draft.source).document;
        GraphNodeID? stage = draft.createFromPort is GraphEndpoint endpoint
            ? new GraphNodeID(ShaderGraphDocument.Read(graph.FindNode(endpoint.nodeID)!, "stage", string.Empty, serialization, context))
            : draft.activeStage
              ?? graph.nodes.FirstOrDefault(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)?.id;
        var node = new GraphNodeRecord(
            new GraphNodeID(Guid.NewGuid().ToString("N")),
            creation.definitionID
        ) { position = draft.menuPosition };
        if (stage is GraphNodeID id)
        {
            node.SetValue("stage", ShaderGraphDocument.Encode(id.value, serialization, context));
        }
        if (creation.definitionID == "inno.shader.stage-input")
        {
            HashSet<string> names = graph.nodes.Where(static value => value.definitionID == "inno.shader.stage-input")
                .Select(value => ShaderGraphDocument.Read(value, "settings", new ShaderGraphInputSettings(), serialization, context).id)
                .ToHashSet(StringComparer.Ordinal);
            string name = "parameter";
            for (int suffix = 2; names.Contains(name); suffix++)
            {
                name = "parameter" + suffix;
            }
            node.SetValue(
                "settings",
                ShaderGraphDocument.Encode(new ShaderGraphInputSettings
                {
                    id = name,
                    kind = ShaderIrInputKind.Uniform,
                    type = new() { id = "float4" },
                    semantic = string.Empty
                }, serialization, context)
            );
        }
        else if (creation.definitionID == ShaderGraphNodes.C_INPUT_DEFINITION_ID)
        {
            node.SetValue(
                ShaderGraphDocument.C_SETTINGS_KEY,
                ShaderGraphDocument.Encode(new ShaderGraphNodeInputSettings(), serialization, context)
            );
        }
        else if (creation.definitionID == ShaderGraphNodes.C_OUTPUT_DEFINITION_ID)
        {
            node.SetValue(
                ShaderGraphDocument.C_SETTINGS_KEY,
                ShaderGraphDocument.Encode(new ShaderGraphNodeOutputSettings(), serialization, context)
            );
        }
        if (draft.createFromPort is GraphEndpoint source)
        {
            ShaderNodePort port = draft.ports[source.nodeID].Single(value => value.id == source.portID.value);
            node.SetValue("type", ShaderGraphDocument.Encode(port.type.id, serialization, context));
            if (creation.definitionID == "inno.shader.reroute")
            {
                node.SetValue("valueType", ShaderGraphDocument.Encode(ShaderGraphType.Capture(port.type), serialization, context));
            }
        }
        if (creation.sourceID != Guid.Empty)
        {
            if (!assets.TryGetInfo(creation.sourceID, out AssetInfo? info) || info is null)
            {
                throw new IOException("Referenced Shader authoring asset is unavailable.");
            }
            node.SetValue("sourceId", ShaderGraphDocument.Encode(creation.sourceID, serialization, context));
            node.SetValue("sourcePath", ShaderGraphDocument.Encode(info.assetPath.ToString(), serialization, context));
            if (creation.definitionID == "inno.shader.source")
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(creation.function);
                node.SetValue("function", ShaderGraphDocument.Encode(creation.function, serialization, context));
            }
            else if (creation.definitionID == ShaderGraphNodes.C_CALL_DEFINITION_ID)
            {
                node.SetValue(
                    ShaderGraphNodes.C_INTERFACE_KEY,
                    ShaderGraphDocument.Encode(definitions.LoadGraphNodeInterface(creation.sourceID), serialization, context)
                );
            }
        }
        return node;
    }

    internal ShaderNodePort? CompatibleInput(
        Draft draft,
        GraphNodeRecord node
    ) {
        if (draft.createFromPort is not GraphEndpoint source)
        {
            return null;
        }
        ShaderNodePort output = draft.ports[source.nodeID].Single(value => value.id == source.portID.value);
        return definitions.Describe(node).FirstOrDefault(
            value => value.direction == GraphPortDirection.Input && value.type.IsEquivalentTo(output.type)
        );
    }

    internal bool CanCreate(
        Draft draft,
        ShaderNodeCreation creation
    ) {
        if (draft.source.readOnly)
        {
            return false;
        }
        if (creation.definitionID is ShaderGraphNodes.C_INPUT_DEFINITION_ID or ShaderGraphNodes.C_OUTPUT_DEFINITION_ID
            && documents.Controller(draft.source).document.nodes.Any(node => node.definitionID == creation.definitionID)
        ) {
                return false;
        }
        if (draft.createFromPort is null)
        {
            return true;
        }
        try
        {
            return CompatibleInput(draft, PrepareNode(draft, creation)) is not null;
        }
        catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or IOException or FormatException)
                                        && RetirementPendingException.Find(failure) is null)
        {
            return false;
        }
    }

    internal void Create(
        Draft draft,
        ShaderNodeCreation creation
    ) {
        GraphNodeRecord node = PrepareNode(draft, creation);
        ShaderNodePort? input = CompatibleInput(draft, node);
        GraphDocument graph = documents.Controller(draft.source).document.Clone();
        graph.AddNode(node);
        if (node.definitionID is ShaderGraphNodes.C_INPUT_DEFINITION_ID or ShaderGraphNodes.C_OUTPUT_DEFINITION_ID
            && !ShaderGraphNodes.IsNodeGraph(graph)
        ) {
            ShaderGraphNodes.WriteSettings(graph, new ShaderGraphNodeSettings(), serialization, context);
        }
        if (node.definitionID == "inno.shader.stage-input")
        {
            graph = ShaderGraphBindings.ChangeInput(
                graph,
                node.id,
                ShaderGraphDocument.Read(node, "settings", new ShaderGraphInputSettings(), serialization, context),
                serialization,
                context
            );
        }
        if (input is not null && draft.createFromPort is GraphEndpoint source)
        {
            graph.AddEdge(
                new GraphEdgeRecord(
                    new GraphEdgeID(Guid.NewGuid().ToString("N")),
                    source,
                    new GraphEndpoint(node.id, new GraphPortID(input.id))
                )
            );
        }
        documents.Controller(draft.source).ReplaceDocument(graph, "Create Shader Node");
        draft.createFromPort = null;
        draft.canvas.SelectNodes([node.id]);
        documents.Observe(draft.source);
    }
}

internal sealed record ShaderNodeCreation(
    string definitionID,
    Guid sourceID = default,
    string function = ""
);
