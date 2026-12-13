using System;
using Inno.Core.Collections;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Provides small backend-neutral starting documents composed exclusively of ordinary graph nodes.
/// </summary>
public sealed class ShaderGraphTemplates
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphPrograms m_shaderGraphPrograms = new();

    /// <summary>
    /// Creates a raster graph accepting clip-space XY positions and an exposed RGBA color.
    /// </summary>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <param name="context">
    /// Complete owner asset/reference context for material defaults.
    /// </param>
    /// <returns>
    /// A valid two-stage document; pipelines may replace its vertex transform or provide their own templates.
    /// </returns>
    public GraphDocument CreateRaster(
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        var pass = new ShaderPassDefinition("Main", ShaderProgramKind.Raster, renderState: new ShaderRenderState()
        {
            cull = ShaderCullMode.None,
            depthCompare = ShaderCompareFunction.Always,
            depthWrite = false,
            blend = new RenderBlendState(RenderBlendMode.Alpha),
            colorWriteMask = 15
        });
        var definition = new ShaderDefinition("New Shader", [new ShaderPropertyDefinition(
            new ShaderPropertyID("color"),
            "Color",
            ShaderPropertyType.Color,
            ShaderStage.Fragment,
            new MaterialValue(new Vector4(1f, 1f, 1f, 1f))
        )], [], [pass]);
        GraphDocument graph = m_shaderGraphDocument.Create(definition, serialization, context);
        GraphNodeRecord vertex = Node("vertex", ShaderGraphDocument.OUTPUT_DEFINITION_ID, 770, 50);
        Set(
            vertex,
            "settings",
            new ShaderGraphStageSettings
            {
                stage = ShaderStage.Vertex,
                outputs = [new ShaderGraphOutput() { id = "position", kind = ShaderIrOutputKind.ClipPosition }]
            }
        );
        GraphNodeRecord fragment = Node("fragment", ShaderGraphDocument.OUTPUT_DEFINITION_ID, 770, 640);
        Set(
            fragment,
            "settings",
            new ShaderGraphStageSettings
            {
                stage = ShaderStage.Fragment,
                outputs = [new ShaderGraphOutput() { id = "color", kind = ShaderIrOutputKind.Color }]
            }
        );
        GraphNodeRecord position = Node("position", "inno.shader.stage-input", 40, 50, vertex);
        Set(
            position,
            "settings",
            new ShaderGraphInputSettings
            {
                id = "position",
                type = new() { id = "float2" },
                kind = ShaderIrInputKind.VertexAttribute,
                semantic = "position"
            }
        );
        GraphNodeRecord construct = Node("clip-position", "inno.shader.construct", 480, 50, vertex);
        Set(construct, "type", "float4");
        for (int index = 0; index < 2; index++)
        {
            GraphNodeRecord extract = Node("axis-" + index, "inno.shader.extract", 340, 280 + index * 270, vertex);
            Set(extract, "type", "float2");
            Set(extract, "index", index);
            Connect(position, "value", extract, "input");
            Connect(extract, "value", construct, "component." + index);
            GraphNodeRecord constant = Node("homogeneous-" + index, "inno.shader.constant", 40, 370 + index * 250, vertex);
            Set(constant, "value", (float)index);
            Connect(constant, "value", construct, "component." + (index + 2));
        }
        Connect(construct, "value", vertex, "position");
        GraphNodeRecord color = Node("color", "inno.shader.stage-input", 480, 920, fragment);
        Set(
            color,
            "settings",
            new ShaderGraphInputSettings
            {
                id = "color",
                type = new() { id = "float4" },
                kind = ShaderIrInputKind.Uniform,
                semantic = string.Empty
            }
        );
        Connect(color, "value", fragment, "color");
        return m_shaderGraphPrograms.Bind(graph, "Main", [vertex.id, fragment.id], serialization, context);

        GraphNodeRecord Node(
            string id,
            string type,
            float x,
            float y,
            GraphNodeRecord? stage = null
        ) {
            var node = new GraphNodeRecord(new GraphNodeID(id), type) { position = new(x, y) };
            if (stage is not null)
            {
                Set(node, "stage", stage.id.value);
            }
            graph.AddNode(node);
            return node;
        }
        void Set<T>(
            GraphNodeRecord node,
            string key,
            T value
        ) => node.SetValue(key, m_shaderGraphDocument.Encode(value, serialization, context));
        void Connect(
            GraphNodeRecord a,
            string output,
            GraphNodeRecord b,
            string input
        ) => graph.AddEdge(
            new GraphEdgeRecord(
                new GraphEdgeID(Guid.NewGuid().ToString("N")),
                new GraphEndpoint(a.id, new GraphPortID(output)),
                new GraphEndpoint(b.id, new GraphPortID(input))
            )
        );
    }
}
