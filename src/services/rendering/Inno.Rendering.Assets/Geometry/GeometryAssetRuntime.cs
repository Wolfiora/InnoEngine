using System;
using System.Collections.Generic;
using System.IO;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Rendering;

namespace Inno.Rendering.Assets;

/// <summary>
/// Decodes normalized CPU geometry committed by mesh importers.
/// </summary>
[StableTypeID("81298da5-7d85-5964-8cb9-6f70a1e0564f")]
public sealed class GeometryAssetRuntime
{
    private readonly GeometryArtifact m_geometryArtifact = new();

    /// <summary>
    /// Decodes the current committed mesh payload.
    /// </summary>
    /// <param name="geometry">
    /// Imported geometry asset.
    /// </param>
    /// <returns>
    /// Normalized vertices, triangle indices and submeshes.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the payload is missing or corrupt.
    /// </exception>
    public GeometryData GetGeometryData(GeometryAsset geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return m_geometryArtifact.Decode(geometry.runtimePayload.Span);
    }
}
