using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Resolves detached assets for one isolated authoring operation.
/// </summary>
public sealed class AuthoringAssetScope : IAssetReferenceResolver, IDisposable
{
    private readonly AssetRuntimeOwner m_owner = new();
    private readonly Dictionary<Guid, AssetObject> m_assets = [];
    private readonly Dictionary<Guid, AuthoringDependency> m_dependencies;
    private readonly ISet<Guid>? m_unavailable;
    private readonly InputLookup? m_lookup;
    private readonly IDisposable? m_binding;
    private IdentityAllocator? m_identities;
    private bool m_loadingInput;
    private bool m_disposed;

    /// <summary>
    /// Binds the worker's type catalog and serializers to a frozen set of inputs.
    /// </summary>
    /// <param name="types">
    /// The active generation of the worker's type catalog.
    /// </param>
    /// <param name="serialization">
    /// The serialization registry for the same generation.
    /// </param>
    /// <param name="dependencies">
    /// Host-owned snapshots copied into the worker for this operation.
    /// </param>
    /// <param name="unavailable">
    /// Element editors can collect missing references while restoring a draft. Imports require complete inputs.
    /// </param>
    public AuthoringAssetScope(
        TypeCatalog types,
        SerializationRegistry serialization,
        IReadOnlyList<AuthoringDependency> dependencies,
        ISet<Guid>? unavailable = null
    ) {
        ArgumentNullException.ThrowIfNull(dependencies);
        m_dependencies = dependencies.ToDictionary(static item => item.persistentID);
        m_unavailable = unavailable;
        this.services = new AssetSerializationServices(types, serialization, this, null);
    }

    /// <summary>
    /// Binds synchronous asset reads for one editing operation. Dispose on the calling thread before returning its response.
    /// </summary>
    /// <param name="types">
    /// Current worker type catalog.
    /// </param>
    /// <param name="serialization">
    /// Serializers for the same generation.
    /// </param>
    /// <param name="deployment">
    /// Borrowed runtime database for a rendered document. Standalone editing tools use detached inputs only.
    /// </param>
    /// <param name="read">
    /// Reads detached authoring properties by ID or by path when the ID is empty.
    /// </param>
    /// <param name="dependencies">
    /// References supplied with a draft or selected by the user.
    /// </param>
    /// <param name="unavailable">
    /// Collects missing element references during the host's reference discovery pass.
    /// </param>
    public AuthoringAssetScope(
        TypeCatalog types,
        SerializationRegistry serialization,
        AssetDatabase? deployment,
        Func<Guid, string, AuthoringDependency?> read,
        IReadOnlyList<AuthoringDependency>? dependencies = null,
        ISet<Guid>? unavailable = null
    ) : this(types, serialization, dependencies ?? [], unavailable)
    {
        ArgumentNullException.ThrowIfNull(read);
        m_lookup = new InputLookup(this, deployment, read);
        m_binding = new AssetExecutionContext().EnterScope(m_lookup);
    }

    /// <summary>
    /// Gets native asset encoding and decoding services for the current operation.
    /// </summary>
    public AssetSerializationServices services { get; }

    /// <summary>
    /// Gets the worker's converters for structured source formats during this operation.
    /// </summary>
    public SerializationRegistry serialization => services.serialization;

    /// <summary>
    /// Gets the reference context bound to this operation's detached assets.
    /// </summary>
    public SerializationContext context => services.context;

    /// <summary>
    /// Looks up a dependency by its persistent identity.
    /// </summary>
    /// <typeparam name="TAsset">
    /// The required asset type.
    /// </typeparam>
    /// <param name="id">
    /// The referenced identity.
    /// </param>
    /// <returns>
    /// The worker-local object or null when the identity is absent or incompatible.
    /// </returns>
    public TAsset? Find<TAsset>(Guid id)
        where TAsset : AssetObject
            => ResolveInput<TAsset>(id, m_lookup?.deployment is not null);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_binding?.Dispose();
        m_disposed = true;
        foreach (AssetObject asset in m_assets.Values)
        {
            m_owner.Release(asset);
        }
        m_assets.Clear();
        m_dependencies.Clear();
        m_identities?.Dispose();
    }

    AssetObject IAssetReferenceResolver.Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        // The host discovers element references before dispatching edits. Preserve that pass even when
        // the same worker can load additional resources explicitly from an editor callback.
        AssetObject? asset = ResolveInput<AssetObject>(persistentID, m_unavailable is null || m_loadingInput);
        if (asset is null && m_unavailable is not null && persistentID != Guid.Empty)
        {
            m_unavailable.Add(persistentID);
            if (!m_assets.TryGetValue(persistentID, out asset))
            {
                Type type = new TypeRef(stableTypeID).Resolve(services.types.current);
                asset = (AssetObject)services.types.current.CreateInstance(type);
                m_identities ??= new IdentityAllocator();
                m_identities.InitializePersistentIdentity(asset, persistentID);
                m_identities.Register(asset, persistentID);
                m_assets.Add(persistentID, asset);
                AssetPath path = lastKnownPath.Length > 0 ? AssetPath.Parse(lastKnownPath) : AssetPath.Project(string.Empty);
                m_owner.Initialize(asset, path, string.Empty, ReadOnlyMemory<byte>.Empty, true, 1);
            }
        }
        if (asset is null || !expectedType.IsInstanceOfType(asset) || services.types.GetTypeRef(asset.GetType()).stableID != stableTypeID)
        {
            throw new InvalidDataException($"Invalid authoring reference '{lastKnownPath}' at '{propertyPath}'.");
        }
        return asset;
    }

    private TAsset? ResolveInput<TAsset>(
        Guid id,
        bool allowLookup
    ) where TAsset : AssetObject
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        m_lookup?.EnsureActive();
        if (!m_dependencies.TryGetValue(id, out AuthoringDependency? dependency))
        {
            if (!allowLookup || m_lookup is null || id == Guid.Empty)
            {
                return null;
            }
            // The verified deployment and the authoring snapshot are disjoint in this generation.
            if (m_lookup.deployment is { } database && database.TryLoad(id, out TAsset? runtime))
            {
                return runtime;
            }
            dependency = m_lookup.Read(id, string.Empty);
            if (dependency is null)
            {
                return null;
            }
            m_dependencies.Add(id, dependency);
        }
        if (m_assets.TryGetValue(id, out AssetObject? existing))
        {
            return existing as TAsset;
        }
        Type assetType = new TypeRef(dependency.typeID).Resolve(services.types.current);
        if (!typeof(TAsset).IsAssignableFrom(assetType))
        {
            return null;
        }
        TAsset asset = (TAsset)services.types.current.CreateInstance(assetType);
        m_identities ??= new IdentityAllocator();
        m_identities.InitializePersistentIdentity(asset, id);
        m_identities.Register(asset, id);
        // Publish the shell before restoring its references so cycles resolve to the same identity.
        m_assets.Add(id, asset);
        bool previous = m_loadingInput;
        m_loadingInput = allowLookup;
        try
        {
            _ = services.serialization.Decode(dependency.properties, reader =>
            {
                reader.RestoreProperties(asset);
                return 0;
            }, services.context);
            m_owner.Initialize(asset, AssetPath.Parse(dependency.path), string.Empty, ReadOnlyMemory<byte>.Empty, false, 1);
            return asset;
        }
        catch
        {
            m_assets.Remove(id);
            m_identities.Unregister(asset);
            m_owner.Release(asset);
            throw;
        }
        finally
        {
            m_loadingInput = previous;
        }
    }

    private sealed class InputLookup(
        AuthoringAssetScope owner,
        AssetDatabase? runtime,
        Func<Guid, string, AuthoringDependency?> read
    ) : IAssetLookup, IAssetResidency
    {
        private readonly int m_thread = Environment.CurrentManagedThreadId;
        private readonly Dictionary<string, Guid> m_paths = new(StringComparer.OrdinalIgnoreCase);

        TAsset IAssetLookup.Load<TAsset>(AssetPath path)
            => ((IAssetLookup)this).TryLoad(path, out TAsset? value)
               ? value!
               : throw new InvalidOperationException($"Editor asset '{path}' is unavailable as '{typeof(TAsset)}'.");

        TAsset IAssetLookup.Load<TAsset>(Guid persistentID)
            => owner.ResolveInput<TAsset>(persistentID, true)
               ?? throw new InvalidOperationException($"Editor asset '{persistentID}' is unavailable as '{typeof(TAsset)}'.");

        bool IAssetLookup.TryLoad<TAsset>(
            AssetPath path,
            out TAsset? asset
        ) where TAsset : class
        {
            EnsureActive();
            asset = null;
            if (runtime is not null && runtime.TryLoad(path, out asset))
            {
                return true;
            }
            string key = path.ToString();
            if (!m_paths.TryGetValue(key, out Guid id))
            {
                AuthoringDependency? input = Read(Guid.Empty, key);
                if (input is null)
                {
                    return false;
                }
                id = input.persistentID;
                m_paths.Add(key, id);
                owner.m_dependencies.TryAdd(id, input);
            }
            return ((IAssetLookup)this).TryLoad(id, out asset);
        }

        bool IAssetLookup.TryLoad<TAsset>(
            Guid persistentID,
            out TAsset? asset
        ) where TAsset : class
        {
            asset = owner.ResolveInput<TAsset>(persistentID, true);
            return asset is not null;
        }

        ValueTask<AssetLease<TAsset>> IAssetResidency.AcquireAsync<TAsset>(
            AssetPath path,
            CancellationToken cancellationToken
        ) {
            EnsureActive();
            return residency.AcquireAsync<TAsset>(path, cancellationToken);
        }

        ValueTask<AssetLease<TAsset>> IAssetResidency.AcquireAsync<TAsset>(
            Guid persistentID,
            CancellationToken cancellationToken
        ) {
            EnsureActive();
            return residency.AcquireAsync<TAsset>(persistentID, cancellationToken);
        }

        ArtifactLease IAssetResidency.AcquireArtifact(
            Guid persistentID,
            string outputName
        ) {
            EnsureActive();
            return residency.AcquireArtifact(persistentID, outputName);
        }

        internal AssetDatabase? deployment => runtime;

        internal void EnsureActive()
        {
            ObjectDisposedException.ThrowIf(owner.m_disposed, owner);
            if (Environment.CurrentManagedThreadId != m_thread)
            {
                throw new InvalidOperationException("Editor inputs must be read on the owning worker thread.");
            }
        }

        internal AuthoringDependency? Read(
            Guid id,
            string path
        ) {
            AuthoringDependency? value = read(id, path);
            if (value is not null && (value.persistentID == Guid.Empty || value.typeID == Guid.Empty
                || (id != Guid.Empty ? value.persistentID != id : !StringComparer.OrdinalIgnoreCase.Equals(path, value.path)))
            ) {
                throw new InvalidDataException("The authoring input does not match the requested asset.");
            }
            return value;
        }

        private AssetDatabase residency => runtime ?? throw new InvalidOperationException("Editing tools have no runtime deployment.");
    }
}
