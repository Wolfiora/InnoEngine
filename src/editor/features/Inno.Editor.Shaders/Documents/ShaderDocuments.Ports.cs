using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Rendering.Shaders;
using Inno.Scripting.Api;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Captures detached ports, unavailable endpoints and neutral node diagnostics without changing the graph or History.
    /// </summary>
    /// <param name="draft">
    /// Active document handle owned by this workspace.
    /// </param>
    /// <returns>
    /// Engine-owned data that remains readable after the document or plugin generation retires.
    /// </returns>
    public ShaderGraphInspection Inspect(ShaderDocument draft)
    {
        RefreshPorts(draft);
        return new(draft.ports, draft.missingPorts, draft.nodeErrors);
    }

    private void RefreshPorts(ShaderDocument draft)
    {
        GraphDocumentController controller = Controller(draft);
        if (draft.portRevision == controller.revision
            && draft.assetRevision == m_assets.revision
            && draft.typeRevision == m_definitions.typeVersion
        ) {
            return;
        }
        draft.ports.Clear();
        draft.missingPorts.Clear();
        draft.nodeErrors.Clear();
        foreach (GraphNodeRecord node in controller.document.nodes)
        {
            if (!draft.portSnapshots.ContainsKey(node.id))
            {
                draft.portSnapshots[node.id] = m_shaderGraphDocument.Read(
                    node,
                    PORT_SNAPSHOT,
                    Array.Empty<ShaderPortSnapshot>(),
                    m_serialization,
                    context
                );
            }
            List<ShaderNodePort> ports = [];
            try
            {
                if (node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
                {
                    ShaderGraphStageSettings settings = m_shaderGraphDocument.Read(
                        node,
                        "settings",
                        new ShaderGraphStageSettings(),
                        m_serialization,
                        context
                    );
                    ports.AddRange(
                        settings.outputs.Select(
                            static output => new ShaderNodePort(
                                output.id,
                                ShaderSourceType.Atomic(
                                    output.kind == ShaderIrOutputKind.Depth
                                    ? "float"
                                    : output.kind == ShaderIrOutputKind.Varying ? "any" : "float4"
                                ),
                                GraphPortDirection.Input
                            )
                        )
                    );
                }
                else
                {
                    ports.AddRange(m_definitions.Describe(node));
                }
            }
            catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                            && RetirementPendingException.Find(failure) is null)
            {
                draft.nodeErrors[node.id] = failure.Message;
            }

            foreach (ShaderPortSnapshot old in draft.portSnapshots[node.id])
            {
                if (!ports.Any(port => port.id == old.id))
                {
                    ports.Add(new ShaderNodePort(old.id, old.type.CreateType(), old.direction, old.required));
                    draft.missingPorts.Add(new GraphEndpoint(node.id, new GraphPortID(old.id)));
                }
            }

            foreach (GraphEdgeRecord edge in controller.document.edges)
            {
                if (edge.input.nodeID == node.id)
                {
                    KeepEndpoint(edge.input, GraphPortDirection.Input);
                }
                if (edge.output.nodeID == node.id)
                {
                    KeepEndpoint(edge.output, GraphPortDirection.Output);
                }
            }

            draft.portSnapshots[node.id] = ports
                .Select(
                    static port => new ShaderPortSnapshot
                    {
                        id = port.id,
                        type = ShaderGraphType.Capture(port.type),
                        direction = port.direction,
                        required = port.required
                    }
                )
                .ToArray();
            draft.ports.Add(node.id, ports.ToArray());
            void KeepEndpoint(
                GraphEndpoint endpoint,
                GraphPortDirection direction
            ) {
                if (ports.Any(port => port.id == endpoint.portID.value))
                {
                    return;
                }
                ports.Add(new ShaderNodePort(endpoint.portID.value, ShaderSourceType.Atomic("missing"), direction, false));
                draft.missingPorts.Add(endpoint);
            }
        }

        draft.portRevision = controller.revision;
        draft.assetRevision = m_assets.revision;
        draft.typeRevision = m_definitions.typeVersion;
        PublishNodeDiagnostics(draft);
    }

    private void PublishNodeDiagnostics(ShaderDocument draft)
    {
        Diagnostic[] diagnostics = draft.nodeErrors
            .Select(
                pair => new Diagnostic(
                    "SHADER_NODE_INVALID",
                    $"Node '{pair.Key.value}' cannot be evaluated: {pair.Value}",
                    DiagnosticSeverity.Error,
                    semanticID: pair.Key.value,
                    objectID: draft.id,
                    location: new DiagnosticLocation(draft.path.ToString())
                )
            )
            .ToArray();
        Diagnostics.Set(draft.id, NODE_DIAGNOSTIC_GROUP, diagnostics, draft.path.ToString());
    }
}
