using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Produces a typed asset and named artifacts inside an isolated authoring worker.
/// </summary>
public interface IAuthoringAssetImporter
{
    /// <summary>
    /// Gets the source suffixes, contribution key and stable destination type.
    /// </summary>
    AuthoringImporter importer { get; }

    /// <summary>
    /// Creates a worker-local asset for serialization before returning to the host.
    /// </summary>
    /// <param name="source">
    /// A detached source captured for the current import.
    /// </param>
    /// <returns>
    /// The candidate object and its runtime artifacts.
    /// </returns>
    AuthoringAssetProduct Import(AuthoringSource source);
}

/// <summary>
/// Holds a worker-owned object and its named runtime outputs until serialization.
/// </summary>
/// <param name="asset">
/// The imported object. Its stable type must match the declared destination.
/// </param>
/// <param name="outputs">
/// Artifact name to byte array, including the runtime output.
/// </param>
public sealed record AuthoringAssetProduct(
    AssetObject asset,
    IReadOnlyDictionary<string, byte[]> outputs
);
