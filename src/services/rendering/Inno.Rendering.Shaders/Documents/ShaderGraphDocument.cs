using System;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering.Assets;

namespace Inno.Rendering.Shaders;

/// <summary>
/// Defines the native graph document protocol shared by shader import, templates and the editor.
/// </summary>
public sealed class ShaderGraphDocument
{
    /// <summary>
    /// Identifies the graph metadata containing the source-free material and pass contract.
    /// </summary>
    public const string DEFINITION_KEY = "inno.shader.definition";

    /// <summary>
    /// Identifies the optional domain target; absent means explicitly authored generic stages.
    /// </summary>
    public const string TARGET_KEY = "inno.shader.target";

    /// <summary>
    /// Identifies a stage output node; its incoming edges name the stage's GPU outputs.
    /// </summary>
    public const string OUTPUT_DEFINITION_ID = "inno.shader.stage-output";

    /// <summary>
    /// Identifies a node property containing its owning stage output node identity.
    /// </summary>
    public const string STAGE_KEY = "stage";

    /// <summary>
    /// Identifies the structured settings stored on a stage output node.
    /// </summary>
    public const string SETTINGS_KEY = "settings";

    /// <summary>
    /// Prefixes stable port IDs storing explicit typed defaults for unconnected inputs.
    /// </summary>
    public const string INPUT_DEFAULT_PREFIX = "input-default.";

    /// <summary>
    /// Reads the stable domain target assignment without resolving extension instances.
    /// </summary>
    /// <param name="graph">
    /// Authored graph.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    /// <returns>
    /// The assigned stable ID, or an empty string for generic explicit stage authoring.
    /// </returns>
    public string ReadTarget(
        GraphDocument graph,
        SerializationRegistry serialization,
        SerializationContext context
    ) => graph.metadata.TryGetValue(TARGET_KEY, out GraphSerializedValue? value)
         ? Decode<string>(value, serialization, context)
         : string.Empty;

    /// <summary>
    /// Assigns a domain target by stable identity without retaining its current provider.
    /// </summary>
    /// <param name="graph">
    /// Document being authored.
    /// </param>
    /// <param name="targetID">
    /// Stable target identity; empty selects explicit generic stage authoring.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner reference context.
    /// </param>
    public void SetTarget(
        GraphDocument graph,
        string targetID,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(targetID);
        if (targetID.Length == 0)
        {
            graph.RemoveMetadata(TARGET_KEY);
        }
        else
        {
            graph.SetMetadata(TARGET_KEY, Encode(targetID, serialization, context));
        }
    }

    /// <summary>
    /// Creates an empty graph with a source-free shader contract; incomplete graphs remain serializable.
    /// </summary>
    /// <param name="definition">
    /// Material parameters, techniques and pass state.
    /// </param>
    /// <param name="serialization">
    /// The owner converter registry.
    /// </param>
    /// <param name="context">
    /// The complete owner reference context.
    /// </param>
    /// <returns>
    /// A detached graph ready for authoring.
    /// </returns>
    public GraphDocument Create(
        ShaderDefinition definition,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(definition);
        var graph = new GraphDocument();
        graph.SetMetadata(DEFINITION_KEY, Encode(serialization.Serialize(definition, context), serialization, context));
        WritePrograms(graph, [], serialization, context);
        return graph;
    }

    /// <summary>
    /// Reads the material and pass contract without evaluating or altering the graph.
    /// </summary>
    /// <param name="graph">
    /// Native shader graph.
    /// </param>
    /// <param name="serialization">
    /// The owner converter registry.
    /// </param>
    /// <param name="context">
    /// The complete owner reference context.
    /// </param>
    /// <returns>
    /// A detached contract; missing or corrupt metadata is an explicit error.
    /// </returns>
    public ShaderDefinition ReadDefinition(
        GraphDocument graph,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        if (!graph.metadata.TryGetValue(DEFINITION_KEY, out GraphSerializedValue? value))
        {
            throw new InvalidOperationException("The shader graph has no program definition.");
        }
        return serialization.Deserialize<ShaderDefinition>(Decode<byte[]>(value, serialization, context), context);
    }

    /// <summary>
    /// Encodes a node or document value through the common native serialization channel.
    /// </summary>
    /// <typeparam name="T">
    /// Native serializable value type.
    /// </typeparam>
    /// <param name="value">
    /// Detached authoring value.
    /// </param>
    /// <param name="serialization">
    /// The owner converter registry.
    /// </param>
    /// <param name="context">
    /// The complete owner reference context.
    /// </param>
    /// <returns>
    /// Neutral bytes suitable for graph persistence and history.
    /// </returns>
    public GraphSerializedValue Encode<T>(
        T value,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(context);
        return new(serialization.Encode(writer => writer.Write("value", value), context));
    }

    /// <summary>
    /// Decodes a graph value against the current owner generation.
    /// </summary>
    /// <typeparam name="T">
    /// Expected native serializable type.
    /// </typeparam>
    /// <param name="value">
    /// Neutral graph value.
    /// </param>
    /// <param name="serialization">
    /// The owner converter registry.
    /// </param>
    /// <param name="context">
    /// The complete owner reference context.
    /// </param>
    /// <returns>
    /// A detached current-generation value.
    /// </returns>
    public T Decode<T>(
        GraphSerializedValue value,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(serialization);
        ArgumentNullException.ThrowIfNull(context);
        return serialization.Decode(value.data.Span, reader => reader.Read<T>("value"), context);
    }

    /// <summary>
    /// Reads a named node value; absent values use the declared default, corrupt values never do.
    /// </summary>
    /// <typeparam name="T">
    /// Expected native serializable type.
    /// </typeparam>
    /// <param name="node">
    /// Neutral node record.
    /// </param>
    /// <param name="key">
    /// Stable property key.
    /// </param>
    /// <param name="defaultValue">
    /// Value used only when the property is absent.
    /// </param>
    /// <param name="serialization">
    /// The owner converter registry.
    /// </param>
    /// <param name="context">
    /// The complete owner reference context.
    /// </param>
    /// <returns>
    /// The decoded value or explicit absent-property default.
    /// </returns>
    public T Read<T>(
        GraphNodeRecord node,
        string key,
        T defaultValue,
        SerializationRegistry serialization,
        SerializationContext context
    ) => node.TryGetValue(key, out GraphSerializedValue? value) ? Decode<T>(value!, serialization, context) : defaultValue;

    internal void WritePrograms(
        GraphDocument graph,
        ShaderGraphPassProgram[] programs,
        SerializationRegistry serialization,
        SerializationContext context
    ) => graph.SetMetadata(ShaderGraphPrograms.BINDINGS_KEY, Encode(programs, serialization, context));

    internal ShaderGraphPassProgram[] ReadPrograms(
        GraphDocument graph,
        SerializationRegistry serialization,
        SerializationContext context
    ) => graph.metadata.TryGetValue(ShaderGraphPrograms.BINDINGS_KEY, out GraphSerializedValue? data)
         ? Decode<ShaderGraphPassProgram[]>(data, serialization, context)
         : throw new InvalidOperationException("The shader document has no pass-to-program references.");
}
