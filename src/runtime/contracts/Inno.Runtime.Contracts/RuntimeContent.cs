using System;
using Inno.Assets;
using Inno.References;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Connects a deployment's artifacts to its current scene read scope.
/// </summary>
/// <param name="artifacts">
/// The deployed artifact source.
/// </param>
/// <param name="open">
/// Opens a bounded read on the active generation.
/// </param>
public sealed class RuntimeContent(
    IAssetArtifactLookup artifacts,
    Func<ContentReadScope> open
) : IRuntimeContent
{
    /// <inheritdoc/>
    public IAssetArtifactLookup artifacts { get; } = artifacts;

    /// <inheritdoc/>
    public ContentReadScope OpenReadScope() => open();
}
