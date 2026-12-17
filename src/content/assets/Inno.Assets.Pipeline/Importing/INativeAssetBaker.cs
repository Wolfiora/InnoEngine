using System;
using System.Collections.Generic;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Opts a native importer into baking its declared source dependencies in the authoring worker.
/// </summary>
public interface INativeAssetBaker
{
    /// <summary>
    /// Updates the detached runtime asset and produces additional named artifacts.
    /// </summary>
    /// <param name="asset">
    /// The imported asset of the declared type.
    /// </param>
    /// <param name="readSource">
    /// Reads captured source bytes by persistent dependency identity.
    /// </param>
    /// <param name="outputs">
    /// Additional name and payload pairs to commit with the runtime output.
    /// </param>
    void Bake(
        AssetObject asset,
        Func<Guid, ReadOnlyMemory<byte>> readSource,
        IDictionary<string, byte[]> outputs
    );
}
