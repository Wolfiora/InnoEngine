using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Keeps graph input edits and the material-visible parameter contract in one neutral document change.
/// </summary>
public sealed class ShaderGraphBindings
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();

    /// <summary>
    /// Removes selected nodes, stage-owned nodes and declarations which lose their last graph owner.
    /// </summary>
    /// <param name="graph">
    /// Current shader graph, never mutated by this operation.
    /// </param>
    /// <param name="nodeIDs">
    /// Explicitly selected node identities. Deleting an output also deletes its stage contents.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context for material defaults.
    /// </param>
    /// <returns>
    /// A detached candidate suitable for one atomic history entry; unrelated incomplete content is retained.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A selected identity is not in the document.
    /// </exception>
    public GraphDocument RemoveNodes(
        GraphDocument graph,
        IEnumerable<GraphNodeID> nodeIDs,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(nodeIDs);
        HashSet<GraphNodeID> removed = [.. nodeIDs];
        foreach (GraphNodeID id in removed)
        {
            if (graph.FindNode(id) is null)
            {
                throw new ArgumentException("A selected shader node is missing.", nameof(nodeIDs));
            }
        }
        GraphDocument candidate = graph.Clone();
        HashSet<string> stages = graph.nodes
            .Where(node => removed.Contains(node.id) && node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            .Select(static node => node.id.value)
            .ToHashSet(StringComparer.Ordinal);
        foreach (GraphNodeRecord node in graph.nodes)
        {
            if (stages.Contains(m_shaderGraphDocument.Read(node, "stage", string.Empty, serialization, context)))
            {
                removed.Add(node.id);
            }
        }

        ShaderGraphPassProgram[] programs = graph.metadata.ContainsKey(ShaderGraphPrograms.BINDINGS_KEY)
                                            ? m_shaderGraphDocument.ReadPrograms(graph, serialization, context)
                                            : [];
        HashSet<string> affectedPasses = programs.Where(program => program.stages.Any(stages.Contains))
            .Select(static program => program.pass)
            .ToHashSet(StringComparer.Ordinal);
        ShaderGraphPassProgram[] retainedPrograms = programs.Where(program => !affectedPasses.Contains(program.pass)).ToArray();
        HashSet<string> retainedStages = retainedPrograms.SelectMany(static program => program.stages).ToHashSet(StringComparer.Ordinal);
        foreach (string stage in programs
            .Where(program => affectedPasses.Contains(program.pass))
            .SelectMany(static program => program.stages)
        ) {
            if (!retainedStages.Contains(stage))
            {
                stages.Add(stage);
            }
        }
        foreach (GraphNodeRecord node in graph.nodes)
        {
            if (stages.Contains(node.id.value)
                || stages.Contains(m_shaderGraphDocument.Read(node, "stage", string.Empty, serialization, context))
            ) {
                removed.Add(node.id);
            }
        }
        HashSet<string> affectedBindings = [];
        foreach (GraphNodeRecord node in graph.nodes.Where(
            node => removed.Contains(node.id) && node.definitionID == "inno.shader.stage-input"
        )) {
            ShaderGraphInputSettings input = m_shaderGraphDocument.Read(
                node,
                "settings",
                new ShaderGraphInputSettings(),
                serialization,
                context
            );
            if (IsBinding(input))
            {
                affectedBindings.Add(input.id);
            }
            affectedBindings.Add(m_shaderGraphDocument.Read(node, "bindingIdentity", string.Empty, serialization, context));
        }
        foreach (GraphNodeID id in removed)
        {
            candidate.RemoveNode(id);
        }
        if (!candidate.metadata.ContainsKey(ShaderGraphDocument.DEFINITION_KEY))
        {
            return candidate;
        }
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(candidate, serialization, context);
        m_shaderGraphDocument.WritePrograms(candidate, retainedPrograms, serialization, context);
        definition.passes = definition.passes.Where(pass => !affectedPasses.Contains(pass.name)).ToArray();
        for (int i = 0; i < definition.techniques.Length; i++)
        {
            ShaderTechniqueDefinition technique = definition.techniques[i];
            technique.passes = technique.passes.Where(pass => !affectedPasses.Contains(pass.passName)).ToArray();
            definition.techniques[i] = technique;
        }
        var remainingBindings = new Dictionary<string, ShaderStage>(StringComparer.Ordinal);
        foreach (GraphNodeRecord node in candidate.nodes.Where(static node => node.definitionID == "inno.shader.stage-input"))
        {
            ShaderGraphInputSettings input = m_shaderGraphDocument.Read(
                node,
                "settings",
                new ShaderGraphInputSettings(),
                serialization,
                context
            );
            string id = string.IsNullOrWhiteSpace(input.id)
                        ? m_shaderGraphDocument.Read(node, "bindingIdentity", string.Empty, serialization, context)
                        : input.id;
            if (!IsBinding(input) || !affectedBindings.Contains(id))
            {
                continue;
            }
            string stageID = m_shaderGraphDocument.Read(node, "stage", string.Empty, serialization, context);
            GraphNodeRecord? output = string.IsNullOrWhiteSpace(stageID) ? null : candidate.FindNode(new GraphNodeID(stageID));
            ShaderStage stage = output is null
                ? ShaderStage.None
                : m_shaderGraphDocument.Read(output, "settings", new ShaderGraphStageSettings(), serialization, context).stage;
            remainingBindings[id] = remainingBindings.GetValueOrDefault(id) | stage;
        }
        definition.properties = definition.properties
            .Where(property => !affectedBindings.Contains(property.id.value) || remainingBindings.ContainsKey(property.id.value))
            .Select(property =>
            {
                if (remainingBindings.TryGetValue(property.id.value, out ShaderStage stagesUsed))
                {
                    property.stages = stagesUsed;
                }
                return property;
            })
            .ToArray();
        candidate.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(serialization.Serialize(definition, context), serialization, context)
        );
        return candidate;
    }

    /// <summary>
    /// Creates a detached candidate with the input and its material/resource declaration updated together.
    /// </summary>
    /// <param name="graph">
    /// Current shader graph, never mutated by this operation.
    /// </param>
    /// <param name="nodeID">
    /// Stage input node identity.
    /// </param>
    /// <param name="settings">
    /// New input settings, including incomplete values while typing.
    /// </param>
    /// <param name="serialization">
    /// Owner native converter registry.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context for texture defaults.
    /// </param>
    /// <returns>
    /// A serializable candidate. Invalid input remains visible for normal graph validation.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The identity does not name a stage input node.
    /// </exception>
    public GraphDocument ChangeInput(
        GraphDocument graph,
        GraphNodeID nodeID,
        ShaderGraphInputSettings settings,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(settings);
        GraphDocument candidate = graph.Clone();
        GraphNodeRecord node = candidate.FindNode(nodeID)
                               ?? throw new ArgumentException("The stage input node is missing.", nameof(nodeID));
        if (node.definitionID != "inno.shader.stage-input")
        {
            throw new ArgumentException("The node is not a stage input.", nameof(nodeID));
        }
        ShaderGraphInputSettings previous = m_shaderGraphDocument.Read(
            node,
            "settings",
            new ShaderGraphInputSettings(),
            serialization,
            context
        );
        // Keep the last declared identity through incomplete text input; clearing a name must not erase its default value.
        if (string.IsNullOrWhiteSpace(previous.id))
        {
            previous.id = m_shaderGraphDocument.Read(node, "bindingIdentity", string.Empty, serialization, context);
        }
        node.SetValue("settings", m_shaderGraphDocument.Encode(settings, serialization, context));
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(candidate, serialization, context);
        List<ShaderPropertyDefinition> properties = definition.properties.ToList();
        ShaderPropertyDefinition? previousProperty = properties
            .Where(value => value.id.value == previous.id)
            .Cast<ShaderPropertyDefinition?>()
            .FirstOrDefault();
        if (IsBinding(previous) && !string.IsNullOrWhiteSpace(previous.id))
        {
            node.SetValue("bindingIdentity", m_shaderGraphDocument.Encode(previous.id, serialization, context));
        }
        if (IsBinding(previous) && (!IsBinding(settings) || !string.IsNullOrWhiteSpace(settings.id) && previous.id != settings.id)
            && !candidate.nodes.Where(value => value.id != nodeID && value.definitionID == "inno.shader.stage-input")
                .Select(value => m_shaderGraphDocument.Read(value, "settings", new ShaderGraphInputSettings(), serialization, context))
                .Any(value => IsBinding(value) && value.id == previous.id)
        ) {
            properties.RemoveAll(value => value.id.value == previous.id);
        }
        if (IsBinding(settings) && !string.IsNullOrWhiteSpace(settings.id) && TryPropertyType(settings.type, out ShaderPropertyType type))
        {
            ShaderPropertyDefinition? existing = properties
                .Where(value => value.id.value == settings.id)
                .Cast<ShaderPropertyDefinition?>()
                .FirstOrDefault();
            ShaderPropertyDefinition? source = existing ?? previousProperty;
            if (type == ShaderPropertyType.Vector4 && source?.type == ShaderPropertyType.Color)
            {
                type = ShaderPropertyType.Color;
            }
            ShaderPropertyBindingKind kind = settings.kind switch
            {
                ShaderIrInputKind.SampledTexture => ShaderPropertyBindingKind.SampledTexture,
                ShaderIrInputKind.Storage => settings.type.isImage
                                             ? ShaderPropertyBindingKind.StorageTexture
                                             : ShaderPropertyBindingKind.StorageBuffer,
                _ => ShaderPropertyBindingKind.Uniform
            };
            ShaderStage stages = ShaderStage.None;
            foreach (GraphNodeRecord input in candidate.nodes.Where(static value => value.definitionID == "inno.shader.stage-input"))
            {
                ShaderGraphInputSettings value = m_shaderGraphDocument.Read(
                    input,
                    "settings",
                    new ShaderGraphInputSettings(),
                    serialization,
                    context
                );
                if (value.id != settings.id || !IsBinding(value))
                {
                    continue;
                }
                string stageID = m_shaderGraphDocument.Read(input, "stage", string.Empty, serialization, context);
                GraphNodeRecord? output = string.IsNullOrWhiteSpace(stageID) ? null : candidate.FindNode(new GraphNodeID(stageID));
                if (output is not null)
                {
                    stages |= m_shaderGraphDocument.Read(output, "settings", new ShaderGraphStageSettings(), serialization, context).stage;
                }
            }
            MaterialValue defaultValue = source?.type == type ? source.Value.defaultValue : default;
            var declaration = new ShaderPropertyDefinition(
                new ShaderPropertyID(settings.id),
                source?.displayName ?? settings.id,
                type,
                stages,
                defaultValue,
                kind,
                settings.type.access,
                source?.bindingOwner ?? (kind is ShaderPropertyBindingKind.StorageBuffer or ShaderPropertyBindingKind.StorageTexture
                                         ? ShaderPropertyBindingOwner.RenderPass
                                         : ShaderPropertyBindingOwner.Material)
            );
            int index = properties.FindIndex(value => value.id.value == settings.id);
            if (index < 0)
            {
                properties.Add(declaration);
            }
            else
            {
                properties[index] = declaration;
            }
            node.SetValue("bindingIdentity", m_shaderGraphDocument.Encode(settings.id, serialization, context));
        }
        definition.properties = properties.ToArray();
        candidate.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(serialization.Serialize(definition, context), serialization, context)
        );
        return candidate;
    }

    private static bool IsBinding(ShaderGraphInputSettings value)
        => value.kind is ShaderIrInputKind.Uniform or ShaderIrInputKind.SampledTexture or ShaderIrInputKind.Storage;

    private static bool TryPropertyType(
        ShaderGraphType value,
        out ShaderPropertyType type
    ) {
        type = value.isStorage
               ? value.isImage
                 ? value.dimension switch
{
    RenderTextureDimension.Texture3D => ShaderPropertyType.Texture3D,
    RenderTextureDimension.Cube => ShaderPropertyType.TextureCube,
    _ => value.isArray ? ShaderPropertyType.Texture2DArray : ShaderPropertyType.Texture2D
}
                 : ShaderPropertyType.Buffer
               : (value.element ?? value).id switch
        {
            "float" => ShaderPropertyType.Float,
            "float2" => ShaderPropertyType.Vector2,
            "float3" => ShaderPropertyType.Vector3,
            "float4" => ShaderPropertyType.Vector4,
            "float4x4" => ShaderPropertyType.Matrix4x4,
            "sampled-texture2d" => ShaderPropertyType.Texture2D,
            "sampled-texture2d-array" => ShaderPropertyType.Texture2DArray,
            "sampled-texture3d" => ShaderPropertyType.Texture3D,
            "sampled-texture-cube" => ShaderPropertyType.TextureCube,
            _ => (ShaderPropertyType)(-1)
        };
        return Enum.IsDefined(type);
    }
}
