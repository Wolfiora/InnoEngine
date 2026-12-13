using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Views a pipeline's canonical assets through one execution scope.
/// </summary>
public sealed class ScopedAssetLookup : IAssetLookup, IAssetReferenceResolver, IAssetResidency, IAssetArtifactLookup, IAuthoringAssetLookup
{
    private readonly AssetPipeline m_pipeline;
    private readonly AssetDeploymentScope m_scope;

    internal ScopedAssetLookup(
        AssetPipeline pipeline,
        AssetDeploymentScope scope
    ) {
        m_pipeline = pipeline;
        m_scope = scope;
    }

    AssetPipeline IAuthoringAssetLookup.authoringPipeline
        => m_scope is AssetDeploymentScope.AuthoringOnly or AssetDeploymentScope.Tests
           ? m_pipeline
           : throw new InvalidOperationException("Editor asset operations require an authoring asset pipeline execution context.");

    /// <summary>
    /// Checks the visibility of a source and its known dependencies without loading it.
    /// </summary>
    /// <param name="path">
    /// The mounted asset source.
    /// </param>
    /// <returns>
    /// Whether the source's scope is available to this lookup.
    /// </returns>
    public bool CanAccess(AssetPath path) => IsVisible(Guid.Empty, path);

    /// <summary>
    /// Gets the published child descriptors visible through this execution scope.
    /// </summary>
    /// <param name="parentID">
    /// The primary asset identity.
    /// </param>
    /// <returns>
    /// Scope-filtered child descriptors without loading their managed objects.
    /// </returns>
    public IReadOnlyList<AssetChildInfo> GetChildren(Guid parentID)
        => m_pipeline.GetChildren(parentID).Where(child => IsVisible(child.persistentID, child.sourcePath)).ToArray();

    TAsset IAssetLookup.Load<TAsset>(AssetPath path)
    {
        RequireVisible(Guid.Empty, path);
        TAsset asset = m_pipeline.Load<TAsset>(path);
        RequireVisible(asset.identity.persistentID, asset.assetPath);
        return asset;
    }

    TAsset IAssetLookup.Load<TAsset>(Guid persistentID)
    {
        RequireVisible(persistentID, default);
        TAsset asset = m_pipeline.Load<TAsset>(persistentID);
        RequireVisible(persistentID, asset.assetPath);
        return asset;
    }

    bool IAssetLookup.TryLoad<TAsset>(
        AssetPath path,
        out TAsset? asset
    ) where TAsset : class
    {
        if (IsVisible(Guid.Empty, path) && m_pipeline.TryLoad(path, out asset)
            && IsVisible(asset!.identity.persistentID, asset.assetPath)
        ) {
            return true;
        }
        asset = null;
        return false;
    }

    bool IAssetLookup.TryLoad<TAsset>(
        Guid persistentID,
        out TAsset? asset
    ) where TAsset : class
    {
        if (IsVisible(persistentID, default) && m_pipeline.TryLoad(persistentID, out asset)
            && IsVisible(persistentID, asset!.assetPath)
        ) {
            return true;
        }
        asset = null;
        return false;
    }

    AssetObject IAssetReferenceResolver.Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        RequireVisible(persistentID, AssetPath.Parse(lastKnownPath));
        AssetObject asset = ((IAssetReferenceResolver)m_pipeline).Resolve(
            persistentID,
            stableTypeID,
            lastKnownPath,
            expectedType,
            propertyPath
        );
        RequireVisible(persistentID, asset.assetPath);
        return asset;
    }

    async ValueTask<AssetLease<TAsset>> IAssetResidency.AcquireAsync<TAsset>(
        AssetPath path,
        CancellationToken cancellationToken
    ) {
        RequireVisible(Guid.Empty, path);
        AssetLease<TAsset> lease = await m_pipeline.AcquireAsync<TAsset>(path, cancellationToken).ConfigureAwait(false);
        return ValidateLease(lease);
    }

    async ValueTask<AssetLease<TAsset>> IAssetResidency.AcquireAsync<TAsset>(
        Guid persistentID,
        CancellationToken cancellationToken
    ) {
        RequireVisible(persistentID, default);
        AssetLease<TAsset> lease = await m_pipeline.AcquireAsync<TAsset>(persistentID, cancellationToken).ConfigureAwait(false);
        return ValidateLease(lease);
    }

    ArtifactLease IAssetArtifactLookup.AcquireArtifact(
        Guid persistentID,
        string outputName
    ) {
        RequireVisible(persistentID, default);
        return m_pipeline.AcquireArtifact(persistentID, outputName);
    }

    ArtifactLease IAssetResidency.AcquireArtifact(
        Guid persistentID,
        string outputName
    ) => ((IAssetArtifactLookup)this).AcquireArtifact(persistentID, outputName);

    bool IAssetArtifactLookup.TryGetArtifact(
        Guid persistentID,
        string outputName,
        out AssetArtifactInfo? artifact
    ) {
        artifact = null;
        return IsVisible(persistentID, default) && m_pipeline.TryGetArtifact(persistentID, outputName, out artifact);
    }

    private bool IsVisible(
        Guid persistentID,
        AssetPath path
    ) => m_pipeline.FindScopeViolation(persistentID, path, m_scope) is null;

    private void RequireVisible(
        Guid persistentID,
        AssetPath path
    ) {
        if (m_pipeline.FindScopeViolation(persistentID, path, m_scope) is { } unavailable)
        {
            throw new InvalidOperationException($"Asset '{unavailable}' is outside the {m_scope} asset scope.");
        }
    }

    private AssetLease<TAsset> ValidateLease<TAsset>(AssetLease<TAsset> lease)
        where TAsset : AssetObject
    {
        try
        {
            RequireVisible(lease.asset.identity.persistentID, lease.asset.assetPath);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }
}
