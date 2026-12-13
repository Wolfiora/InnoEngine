using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Inno.Assets;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Editor.ProjectTests;

// Materializes canonical, worker-local fixtures on demand. The owner checks scope and dependencies before sending bytes.
internal sealed class ProjectTestAssets(
    TypeCacheSnapshot types,
    SerializationRegistry serialization,
    ProjectTestChannel channel
) : IAssetLookup, IAssetReferenceResolver, IAssetArtifactLookup, IDisposable
{
    private readonly ArtifactRetention m_artifacts = new();
    private readonly AssetSerializationContext m_serializationContext = new();
    private readonly AssetRuntimeOwner m_owner = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly Dictionary<Guid, AssetObject> m_byID = [];
    private readonly Dictionary<AssetPath, AssetObject> m_byPath = [];

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (AssetObject asset in m_byID.Values)
        {
            m_owner.Release(asset);
        }
        m_identities.Dispose();
    }

    ArtifactLease IAssetArtifactLookup.AcquireArtifact(
        Guid persistentID,
        string outputName
    ) {
        var request = new ProjectTestOperation(assetID: persistentID, artifactOutput: outputName, includeBytes: true);
        if (channel.Send(request).artifact is not { bytes: { } bytes } data
            || outputName != data.outputName || bytes.LongLength != data.length
            || Convert.ToHexString(SHA256.HashData(bytes)) != data.contentHash
        ) {
            throw new InvalidDataException("Missing or mismatched fixture artifact.");
        }
        return m_artifacts.Retain(Describe(data), () => new MemoryStream(bytes, writable: false));
    }

    bool IAssetArtifactLookup.TryGetArtifact(
        Guid persistentID,
        string outputName,
        out AssetArtifactInfo? artifact
    ) {
        var request = new ProjectTestOperation(assetID: persistentID, artifactOutput: outputName);
        artifact = channel.Send(request).artifact is { } data ? Describe(data) : null;
        return artifact is not null;
    }

    TAsset IAssetLookup.Load<TAsset>(AssetPath path)
        => Find(path) as TAsset ?? throw new InvalidOperationException($"Unavailable test asset '{path}'.");

    TAsset IAssetLookup.Load<TAsset>(Guid persistentID)
        => Find(persistentID) as TAsset ?? throw new InvalidOperationException($"Unavailable test asset '{persistentID}'.");

    bool IAssetLookup.TryLoad<TAsset>(
        AssetPath path,
        out TAsset? asset
    ) where TAsset : class
    {
        asset = Find(path) as TAsset;
        return asset is not null;
    }

    bool IAssetLookup.TryLoad<TAsset>(
        Guid persistentID,
        out TAsset? asset
    ) where TAsset : class
    {
        asset = Find(persistentID) as TAsset;
        return asset is not null;
    }

    AssetObject IAssetReferenceResolver.Resolve(
        Guid persistentID,
        Guid stableTypeID,
        string lastKnownPath,
        Type expectedType,
        string propertyPath
    ) {
        AssetObject? asset = Find(persistentID);
        if (asset is null || !expectedType.IsInstanceOfType(asset) || types.GetTypeRef(asset.GetType()).stableID != stableTypeID)
        {
            throw new InvalidDataException($"Invalid fixture reference '{lastKnownPath}' at '{propertyPath}'.");
        }
        return asset;
    }

    private AssetObject? Find(AssetPath path)
    {
        if (!m_byPath.TryGetValue(path, out AssetObject? asset))
        {
            asset = Restore(channel.Send(new ProjectTestOperation(assetPath: path.ToString())).asset);
            if (asset is not null)
            {
                m_byPath[path] = asset;
            }
        }
        return asset;
    }

    private AssetObject? Find(Guid id)
        => m_byID.TryGetValue(id, out AssetObject? asset)
           ? asset
           : Restore(channel.Send(new ProjectTestOperation(assetID: id)).asset);

    private AssetObject? Restore(ProjectTestAsset? data)
    {
        if (data is null)
        {
            return null;
        }
        if (m_byID.TryGetValue(data.id, out AssetObject? cached))
        {
            return cached;
        }
        Type type = new TypeRef(data.typeID).Resolve(types);
        AssetObject asset = (AssetObject)types.CreateInstance(type);
        m_identities.InitializePersistentIdentity(asset, data.id);
        m_identities.Register(asset, data.id);
        m_byID.Add(data.id, asset);
        try
        {
            serialization.RestorePropertiesData(asset, data.properties, context: m_serializationContext.Create(this));
            m_owner.Initialize(asset, AssetPath.Parse(data.path), string.Empty, data.payload, false, data.version);
            return asset;
        }
        catch
        {
            m_byID.Remove(data.id);
            m_identities.Unregister(asset);
            m_owner.Release(asset);
            throw;
        }
    }

    private static AssetArtifactInfo Describe(ProjectTestArtifact data)
        => new(new AssetArtifactKey(data.key), data.outputName, data.contentHash, data.length);
}
