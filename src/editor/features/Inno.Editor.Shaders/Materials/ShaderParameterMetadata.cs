using System;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Reads and updates editor presentation metadata on shader graph parameters.
/// </summary>
public sealed class ShaderParameterMetadata
{
    private const string PREFIX = "inno.editor.parameter.";

    private readonly ShaderGraphDocument m_shaderGraphDocument = new();

    /// <summary>
    /// Reads detached presentation for one binding, defaulting only when no presentation was authored.
    /// </summary>
    /// <param name="graph">
    /// Authoring graph, not a runtime Shader program.
    /// </param>
    /// <param name="propertyID">
    /// Stable parameter identity shared by all its nodes.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner serialization context.
    /// </param>
    /// <returns>
    /// The authored presentation, or ordinary visible, unbounded defaults.
    /// </returns>
    public ShaderParameterPresentation Read(
        GraphDocument graph,
        ShaderPropertyID propertyID,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        return graph.metadata.TryGetValue(PREFIX + propertyID.value, out GraphSerializedValue? encoded)
               ? serialization.Deserialize<ShaderParameterPresentation>(
                   m_shaderGraphDocument.Decode<byte[]>(encoded!, serialization, context),
                   context
               )
               : new ShaderParameterPresentation();
    }

    /// <summary>
    /// Writes presentation to a detached graph without changing any default, Material, or compiled program.
    /// </summary>
    /// <param name="graph">
    /// Detached graph owned by the caller's History transaction.
    /// </param>
    /// <param name="propertyID">
    /// Stable parameter identity.
    /// </param>
    /// <param name="presentation">
    /// Detached Inspector settings.
    /// </param>
    /// <param name="serialization">
    /// Current owner converters.
    /// </param>
    /// <param name="context">
    /// Complete owner serialization context.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identity or range is invalid, or a bound cannot be represented by a scalar Shader Float.
    /// </exception>
    public void Write(
        GraphDocument graph,
        ShaderPropertyID propertyID,
        ShaderParameterPresentation presentation,
        SerializationRegistry serialization,
        SerializationContext context
    ) {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(presentation);
        if (!propertyID.isValid || !double.IsFinite(presentation.minimum) || !double.IsFinite(presentation.maximum)
            || presentation.minimum < -float.MaxValue || presentation.maximum > float.MaxValue
            || presentation.minimum > presentation.maximum
        ) {
            throw new ArgumentException("Parameter presentation requires a stable identity and finite ordered Float bounds.");
        }
        graph.SetMetadata(
            PREFIX + propertyID.value,
            m_shaderGraphDocument.Encode(serialization.Serialize(presentation, context), serialization, context)
        );
    }
}
