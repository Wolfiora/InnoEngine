using System;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Stages independently addressable children in one producer's import candidate.
/// </summary>
public interface IAssetChildWriter
{
    /// <summary>
    /// Adds a new managed child to the current candidate.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The assignable child asset type. The concrete asset type must have a stable type identity.
    /// </typeparam>
    /// <param name="localID">
    /// The persistent producer-local identity. Preserve this value across renames and reordering.
    /// </param>
    /// <param name="asset">
    /// The completed child object. The producer transfers ownership and must not mutate it after adding it.
    /// </param>
    /// <param name="presentation">
    /// The label and optional icon for editor presentation.
    /// </param>
    /// <param name="runtimePayload">
    /// The optional immutable payload read by the child at runtime.
    /// </param>
    /// <param name="deploymentScope">
    /// The child's deployment scope, further constrained by the parent source scope.
    /// </param>
    void Add<TAsset>(
        Guid localID,
        TAsset asset,
        AssetChildPresentation presentation,
        ReadOnlyMemory<byte> runtimePayload = default,
        AssetDeploymentScope deploymentScope = AssetDeploymentScope.Runtime
    ) where TAsset : AssetObject;
}
