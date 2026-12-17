using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    private readonly IdentityAllocator m_identities = new();
    private readonly Dictionary<Guid, AssetObject> m_assets = [];
    private readonly Dictionary<Guid, AuthoringDependency> m_dependencies;
    private readonly ISet<Guid>? m_unavailable;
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
    /// Gets native asset encoding and decoding services for the current operation.
    /// </summary>
    public AssetSerializationServices services { get; }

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
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_dependencies.TryGetValue(id, out AuthoringDependency? dependency))
        {
            return null;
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
        m_identities.InitializePersistentIdentity(asset, id);
        m_identities.Register(asset, id);
        // Publish the shell before restoring its references so cycles resolve to the same identity.
        m_assets.Add(id, asset);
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
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        foreach (AssetObject asset in m_assets.Values)
        {
            m_owner.Release(asset);
        }
        m_assets.Clear();
        m_dependencies.Clear();
        m_identities.Dispose();
    }

    AssetObject IAssetReferenceResolver.Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        AssetObject? asset = Find<AssetObject>(persistentID);
        if (asset is null && m_unavailable is not null && persistentID != Guid.Empty)
        {
            m_unavailable.Add(persistentID);
            if (!m_assets.TryGetValue(persistentID, out asset))
            {
                Type type = new TypeRef(stableTypeID).Resolve(services.types.current);
                asset = (AssetObject)services.types.current.CreateInstance(type);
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
}
