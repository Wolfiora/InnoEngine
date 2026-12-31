using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetPipeline
{
    /// <summary>
    /// Freezes imported authoring-only properties for one isolated document exchange.
    /// </summary>
    /// <returns>
    /// A detached lookup by persistent ID or, with an empty ID, by canonical source path.
    /// Treat returned bytes as immutable. The matching deployment owns runtime dependencies.
    /// </returns>
    [ScriptingApiIgnore]
    public Func<Guid, string, AuthoringDependency?> CaptureAuthoringInputs()
        => GetLoader().CaptureAuthoringInputs(static scope => scope == AssetDeploymentScope.AuthoringOnly);

    /// <summary>
    /// Freezes the inputs visible to editing tools that have no deployed runtime database.
    /// </summary>
    /// <returns>
    /// An immutable lookup by persistent ID or canonical path, excluding test assets.
    /// </returns>
    [ScriptingApiIgnore]
    public Func<Guid, string, AuthoringDependency?> CaptureEditorInputs()
        => GetLoader().CaptureAuthoringInputs(static scope => AssetScopeRules.CanReference(AssetDeploymentScope.AuthoringOnly, scope));

    /// <summary>
    /// Creates a read-only view that applies asset visibility to a script execution scope.
    /// </summary>
    /// <param name="scope">
    /// The scope allowed to see assets and their dependency closure.
    /// </param>
    /// <returns>
    /// A borrowed view of this pipeline for the duration of the owning execution session.
    /// </returns>
    [ScriptingApiIgnore]
    public ScopedAssetLookup ForScope(AssetDeploymentScope scope)
    {
        if (!Enum.IsDefined(scope))
        {
            throw new ArgumentOutOfRangeException(nameof(scope));
        }
        return new ScopedAssetLookup(this, scope);
    }

    /// <summary>
    /// Loads a canonical asset by isolated source path.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <returns>
    /// The canonical asset instance.
    /// </returns>
    public TAsset Load<TAsset>(AssetPath path)
        where TAsset : AssetObject
    {
        AssetObject? asset = GetLoader().Load(path, typeof(TAsset));
        return asset as TAsset ?? throw new InvalidOperationException(
            $"Asset '{path}' cannot be loaded as '{typeof(TAsset).FullName}'."
        );
    }

    /// <summary>
    /// Loads a canonical asset by persistent identity.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="persistentID">
    /// The persistent asset identity.
    /// </param>
    /// <returns>
    /// The canonical asset instance.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no compatible asset can be loaded.
    /// </exception>
    public TAsset Load<TAsset>(Guid persistentID)
        where TAsset : AssetObject
    {
        AssetObject? asset = GetLoader().Load(persistentID, typeof(TAsset));
        return asset as TAsset ?? throw new InvalidOperationException(
            $"Asset '{persistentID}' cannot be loaded as '{typeof(TAsset).FullName}'."
        );
    }

    /// <summary>
    /// Loads a canonical asset using a runtime asset type selected by an authoring workflow.
    /// </summary>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <param name="assetType">
    /// The required concrete or base asset type.
    /// </param>
    /// <returns>
    /// The canonical asset instance assignable to <paramref name="assetType"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="assetType"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="assetType"/> does not derive from <see cref="AssetObject"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no compatible canonical asset can be loaded.
    /// </exception>
    [ScriptingApiIgnore]
    public AssetObject Load(
        AssetPath path,
        Type assetType
    ) {
        ArgumentNullException.ThrowIfNull(assetType);
        if (!typeof(AssetObject).IsAssignableFrom(assetType))
        {
            throw new ArgumentException(
                $"Asset type '{assetType.FullName}' must derive from '{typeof(AssetObject).FullName}'.",
                nameof(assetType)
            );
        }
        return GetLoader().Load(path, assetType) ?? throw new InvalidOperationException(
            $"Asset '{path}' cannot be loaded as '{assetType.FullName}'."
        );
    }

    /// <summary>
    /// Tries to load a canonical asset by isolated source path.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <param name="asset">
    /// The canonical asset when successful.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible asset was loaded.
    /// </returns>
    public bool TryLoad<TAsset>(
        AssetPath path,
        out TAsset? asset
    ) where TAsset : AssetObject
    {
        bool success = GetLoader().TryLoad(path, typeof(TAsset), out AssetObject? value);
        asset = value as TAsset;
        return success && asset is not null;
    }

    /// <summary>
    /// Tries to load a canonical asset by persistent identity.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="persistentID">
    /// The persistent asset identity.
    /// </param>
    /// <param name="asset">
    /// The canonical asset when successful.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible asset was loaded.
    /// </returns>
    public bool TryLoad<TAsset>(
        Guid persistentID,
        out TAsset? asset
    ) where TAsset : AssetObject
    {
        bool success = GetLoader().TryLoad(persistentID, typeof(TAsset), out AssetObject? value);
        asset = value as TAsset;
        return success && asset is not null;
    }

    /// <summary>
    /// Asynchronously loads a canonical asset by isolated source path.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for the current caller's wait.
    /// </param>
    /// <returns>
    /// The canonical asset instance.
    /// </returns>
    public async ValueTask<TAsset> LoadAsync<TAsset>(
        AssetPath path,
        CancellationToken cancellationToken = default
    ) where TAsset : AssetObject
    {
        AssetLoader loader = GetLoader();
        AssetObject? asset = await loader
            .LoadAsync(path, typeof(TAsset), cancellationToken)
            .ConfigureAwait(false);
        return asset as TAsset ?? throw new InvalidOperationException(
            $"Asset '{path}' cannot be loaded as '{typeof(TAsset).FullName}'."
        );
    }

    /// <summary>
    /// Asynchronously loads a canonical asset by persistent identity.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="persistentID">
    /// The persistent asset identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for the current caller's wait.
    /// </param>
    /// <returns>
    /// The canonical asset instance.
    /// </returns>
    public async ValueTask<TAsset> LoadAsync<TAsset>(
        Guid persistentID,
        CancellationToken cancellationToken = default
    ) where TAsset : AssetObject
    {
        AssetLoader loader = GetLoader();
        AssetObject? asset = await loader
            .LoadAsync(persistentID, typeof(TAsset), cancellationToken)
            .ConfigureAwait(false);
        return asset as TAsset ?? throw new InvalidOperationException(
            $"Asset '{persistentID}' cannot be loaded as '{typeof(TAsset).FullName}'."
        );
    }

    /// <summary>
    /// Asynchronously acquires a canonical authoring asset by path for an explicit managed lifetime.
    /// </summary>
    /// <typeparam name="TAsset">
    /// Required asset contract.
    /// </typeparam>
    /// <param name="path">
    /// Mount-qualified logical asset path.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for this caller's asynchronous wait.
    /// </param>
    /// <returns>
    /// A lease whose strong reference participates in the existing reachability sweep.
    /// </returns>
    public async ValueTask<AssetLease<TAsset>> AcquireAsync<TAsset>(
        AssetPath path,
        CancellationToken cancellationToken = default
    ) where TAsset : AssetObject
    {
        TAsset asset = await LoadAsync<TAsset>(path, cancellationToken).ConfigureAwait(false);
        return CreateAssetLease(asset, static () => {});
    }

    /// <summary>
    /// Asynchronously acquires a canonical authoring asset by persistent identity.
    /// </summary>
    /// <typeparam name="TAsset">
    /// Required asset contract.
    /// </typeparam>
    /// <param name="persistentID">
    /// Persistent asset identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for this caller's asynchronous wait.
    /// </param>
    /// <returns>
    /// A lease whose strong reference participates in the existing reachability sweep.
    /// </returns>
    public async ValueTask<AssetLease<TAsset>> AcquireAsync<TAsset>(
        Guid persistentID,
        CancellationToken cancellationToken = default
    ) where TAsset : AssetObject
    {
        TAsset asset = await LoadAsync<TAsset>(persistentID, cancellationToken).ConfigureAwait(false);
        return CreateAssetLease(asset, static () => {});
    }

    /// <summary>
    /// Gets isolated source paths for all canonical loaded assets.
    /// </summary>
    /// <returns>
    /// A stable isolated path snapshot.
    /// </returns>
    public IReadOnlyList<AssetPath> GetLoadedPaths() => GetLoader().GetLoadedPaths();

    /// <summary>
    /// Reads direct import and runtime edges without loading assets or scanning source files.
    /// </summary>
    /// <param name="path">
    /// Indexed source to inspect.
    /// </param>
    /// <param name="incoming">
    /// True for consumers of the source, false for its dependencies.
    /// </param>
    /// <returns>
    /// Detached catalog edges in stable path order.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<AssetLink> GetLinks(
        AssetPath path,
        bool incoming
    ) => GetLoader().GetLinks(path, incoming);

    /// <summary>
    /// Gets direct or transitive runtime dependencies of an asset.
    /// </summary>
    /// <param name="asset">
    /// The asset to query.
    /// </param>
    /// <param name="recursive">
    /// Whether transitive dependencies should be included.
    /// </param>
    /// <returns>
    /// The dependency descriptors.
    /// </returns>
    public IReadOnlyList<AssetDependency> GetDependencies(
        AssetObject asset,
        bool recursive = false
    ) => GetLoader().GetDependencies(asset, recursive);

    /// <summary>
    /// Gets source import dependencies that invalidate an asset artifact.
    /// </summary>
    /// <param name="asset">
    /// The asset to query.
    /// </param>
    /// <param name="recursive">
    /// Whether transitive source dependencies should be included.
    /// </param>
    /// <returns>
    /// Canonical isolated source paths in stable order.
    /// </returns>
    public IReadOnlyList<AssetPath> GetImportDependencies(
        AssetObject asset,
        bool recursive = false
    ) => GetLoader().GetImportDependencies(asset, recursive);

    /// <summary>
    /// Gets an engine-known reference diagnostic snapshot.
    /// </summary>
    /// <param name="asset">
    /// The asset to inspect.
    /// </param>
    /// <returns>
    /// The reference diagnostic snapshot.
    /// </returns>
    public AssetReferenceInfo GetReferenceInfo(AssetObject asset) => GetLoader().GetReferenceInfo(asset);

    AssetObject IAssetReferenceResolver.Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        try
        {
            return GetLoader().ResolveReference(persistentID, stableTypeID, lastKnownPath, expectedType);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                $"Asset reference '{persistentID:D}' at '{propertyPath}' cannot be resolved as "
                + $"'{expectedType.FullName}'.",
                exception
            );
        }
    }

    internal string? FindScopeViolation(
        Guid persistentID,
        AssetPath path,
        AssetDeploymentScope scope
    ) => GetLoader().FindScopeViolation(persistentID, path, scope);

    private AssetLoader GetLoader()
    {
        EnsureAccess();
        _ = m_types.current;
        AssetLoader loader = isInitialized && m_loader is not null
                             ? m_loader
                             : throw new InvalidOperationException("AssetPipeline is not initialized.");
        return loader;
    }
}
