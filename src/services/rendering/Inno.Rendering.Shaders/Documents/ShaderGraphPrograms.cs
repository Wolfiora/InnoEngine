using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Edits pass-to-program references without copying computation or changing runtime render states.
/// </summary>
public sealed class ShaderGraphPrograms
{
    /// <summary>
    /// Identifies native metadata holding pass references to shared stage programs.
    /// </summary>
    public const string BINDINGS_KEY = "inno.shader.programs";

    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphBindings m_shaderGraphBindings = new();

    /// <summary>
    /// Reads detached pass-to-stage references, including unresolved authored identities.
    /// </summary>
    /// <param name="graph">
    /// Shader authoring document.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    /// <returns>
    /// Detached native references; corrupt or missing program metadata is an error.
    /// </returns>
    public ShaderGraphPassProgram[] Read(
        GraphDocument graph,
        SerializationRegistry serialization,
        SerializationContext context
    ) => m_shaderGraphDocument.ReadPrograms(graph, serialization, context);

    /// <summary>
    /// Assigns existing shared stages to one pass in an atomic detached candidate.
    /// </summary>
    /// <param name="graph">
    /// Source document, never modified.
    /// </param>
    /// <param name="pass">
    /// Existing pass identity.
    /// </param>
    /// <param name="stages">
    /// Existing stage output node identities; an empty set preserves an incomplete pass.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    /// <returns>
    /// A candidate suitable for one shared History transaction.
    /// </returns>
    public GraphDocument Bind(
        GraphDocument graph,
        string pass,
        IEnumerable<GraphNodeID> stages,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(stages);
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, serialization, context);
        if (!definition.passes.Any(value => value.name == pass))
        {
            throw new ArgumentException($"Unknown pass '{pass}'.", nameof(pass));
        }
        string[] references = stages.Select(static value => value.value).ToArray();
        if (references.Distinct(StringComparer.Ordinal).Count() != references.Length)
        {
            throw new ArgumentException("A pass cannot reference the same stage twice.", nameof(stages));
        }
        foreach (string id in references)
        {
            if (graph.FindNode(new GraphNodeID(id))?.definitionID != ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            {
                throw new ArgumentException($"Stage program '{id}' is unavailable.", nameof(stages));
            }
        }
        GraphDocument candidate = graph.Clone();
        ShaderGraphPassProgram[] bindings = Read(graph, serialization, context);
        int index = Array.FindIndex(bindings, value => value.pass == pass);
        var binding = new ShaderGraphPassProgram { pass = pass, stages = references };
        if (index < 0)
        {
            bindings = [.. bindings, binding];
        }
        else
        {
            bindings[index] = binding;
        }
        m_shaderGraphDocument.WritePrograms(candidate, bindings, serialization, context);
        return candidate;
    }

    /// <summary>
    /// Removes a pass and only computations whose final referencing pass was removed.
    /// </summary>
    /// <param name="graph">
    /// Source document, never modified.
    /// </param>
    /// <param name="pass">
    /// Existing pass identity.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    /// <returns>
    /// A candidate preserving programs shared by other passes and their parameter declarations.
    /// </returns>
    public GraphDocument RemovePass(
        GraphDocument graph,
        string pass,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(graph, serialization, context);
        if (!definition.passes.Any(value => value.name == pass))
        {
            throw new ArgumentException($"Unknown pass '{pass}'.", nameof(pass));
        }
        ShaderGraphPassProgram[] bindings = Read(graph, serialization, context);
        string[] removedStages = bindings.Where(value => value.pass == pass).SelectMany(static value => value.stages).ToArray();
        ShaderGraphPassProgram[] remaining = bindings.Where(value => value.pass != pass).ToArray();
        HashSet<string> retained = remaining.SelectMany(static value => value.stages).ToHashSet(StringComparer.Ordinal);
        GraphDocument candidate = graph.Clone();
        definition.passes = definition.passes.Where(value => value.name != pass).ToArray();
        for (int index = 0; index < definition.techniques.Length; index++)
        {
            ShaderTechniqueDefinition technique = definition.techniques[index];
            technique.passes = technique.passes.Where(value => value.passName != pass).ToArray();
            definition.techniques[index] = technique;
        }
        candidate.SetMetadata(
            ShaderGraphDocument.DEFINITION_KEY,
            m_shaderGraphDocument.Encode(serialization.Serialize(definition, context), serialization, context)
        );
        m_shaderGraphDocument.WritePrograms(candidate, remaining, serialization, context);
        return m_shaderGraphBindings.RemoveNodes(
            candidate,
            removedStages.Where(id => !retained.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .Select(static id => new GraphNodeID(id))
                .Where(id => candidate.FindNode(id) is not null),
            serialization,
            context
        );
    }
}
