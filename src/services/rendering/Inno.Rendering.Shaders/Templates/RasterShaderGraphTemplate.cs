using Inno.Core.Collections;
using Inno.Core.Serialization;

namespace Inno.Rendering.Shaders;

[ShaderGraphTemplate("inno.shader.raster", "Raster")]
internal sealed class RasterShaderGraphTemplate : ShaderGraphTemplate
{
    private readonly ShaderGraphTemplates m_shaderGraphTemplates = new();

    /// <summary>
    /// Creates and validates a caller-owned value value.
    /// </summary>
    /// <param name="serialization">
    /// The serialization consumed by create; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated graph document that represents the completed operation.
    /// </returns>
public override GraphDocument Create(
    SerializationRegistry serialization,
    SerializationContext context
) => m_shaderGraphTemplates.CreateRaster(serialization, context);
}
