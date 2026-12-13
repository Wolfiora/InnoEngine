using System;
using System.Collections.Generic;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Produces children for a declared parent asset type inside the worker.
/// </summary>
public interface IAuthoringChildContributor
{
    /// <summary>
    /// Gets the stable contributor and asset type identities.
    /// </summary>
    AuthoringContributor contributor { get; }

    /// <summary>
    /// Builds detached child candidates for a single source.
    /// </summary>
    /// <param name="source">
    /// Frozen source identity, path and contents.
    /// </param>
    /// <returns>
    /// Children with unique local identities owned by this contributor.
    /// </returns>
    IReadOnlyList<AuthoringChild> Contribute(AuthoringSource source);
}

/// <summary>
/// Declares the asset types handled by one contributor.
/// </summary>
/// <param name="id">
/// Stable producer identity.
/// </param>
/// <param name="parentTypeID">
/// Stable parent asset type.
/// </param>
/// <param name="childTypeID">
/// Stable child asset type.
/// </param>
public sealed record AuthoringContributor(
    string id,
    Guid parentTypeID,
    Guid childTypeID
);

/// <summary>
/// Contains an asset that stays in the worker until serialization.
/// </summary>
/// <param name="localID">
/// Stable identity within the producer and parent.
/// </param>
/// <param name="asset">
/// The worker-owned asset.
/// </param>
/// <param name="presentation">
/// Browser label and optional icon.
/// </param>
/// <param name="runtimePayload">
/// Runtime artifact, empty for authoring-only data.
/// </param>
/// <param name="deploymentScope">
/// Narrowest intended scope for this child.
/// </param>
public sealed record AuthoringChild(
    Guid localID,
    AssetObject asset,
    AssetChildPresentation presentation,
    byte[] runtimePayload,
    AssetDeploymentScope deploymentScope
);
