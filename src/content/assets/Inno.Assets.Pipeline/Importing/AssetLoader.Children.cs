using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Assets;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetLoader
{
    /// <summary>
    /// Lists currently published children in stable identity order without loading their managed objects.
    /// </summary>
    /// <param name="parentID">
    /// The persistent identity of the source asset.
    /// </param>
    /// <returns>
    /// The last successfully published child descriptors, excluding removed children.
    /// </returns>
    public IReadOnlyList<AssetChildInfo> GetChildren(Guid parentID)
        => Execute(() =>
        {
            if (!m_recordsByID.ContainsKey(parentID))
            {
                LoadCatalogLocked();
            }
            return GetChildRecordsLocked(parentID)
                .Where(static record => !record.meta.isTombstone)
                .OrderBy(static record => record.persistentID)
                .Select(CreateChildInfo)
                .ToArray();
        });

    internal void ValidateContributors(IAuthoringImportSource source)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AuthoringContributor entry in source.contributors)
        {
            if (!ids.Add(entry.id) || m_childContributors.Contains(entry.id))
            {
                throw new InvalidOperationException($"Duplicate child producer '{entry.id}'.");
            }
        }
    }

    internal AssetChildInfo? GetChildInfo(Guid persistentID)
        => Execute<AssetChildInfo?>(() => (
            m_recordsByID.TryGetValue(persistentID, out AssetRecord? record)
            && record.meta.parentPersistentId != Guid.Empty ? CreateChildInfo(record) : null
        ));

    private IEnumerable<AssetRecord> GetChildRecordsLocked(Guid parentID)
        => m_childrenByParent.TryGetValue(parentID, out HashSet<Guid>? children)
           ? children.Select(id => m_recordsByID[id])
           : [];

    private IReadOnlyList<AssetChildImport> ContributeChildrenLocked(
        AssetImporter importer,
        AssetImportContext source,
        AssetImportProduct product,
        byte[]? metadata
    ) {
        var children = new List<AssetChildImport>(product.children);
        foreach (AssetChildContributorRegistry.Entry entry in m_childContributors.For(importer.targetAssetType))
        {
            m_importCancellation.ThrowIfCancellationRequested();
            if (string.Equals(entry.id, importer.importerID, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Child contributor '{entry.id}' duplicates the primary importer identity.");
            }
            var writer = new AssetChildWriter(entry.id);
            try
            {
                var context = new AssetChildContext(
                    source,
                    product.outputs,
                    RestoreSettingsLocked(entry.contributor.CreateSettings(), ReadContributorSettings(metadata, entry.id), source)
                );
                entry.contributor.ContributeInternalAsync(context, writer, m_importCancellation).AsTask().GetAwaiter().GetResult();
                children.AddRange(writer.Complete());
            }
            finally
            {
                writer.Close();
            }
        }
        if (m_importers.authoring.active.source is { } worker)
        {
            foreach (AuthoringContributor entry in ChildProducers(importer, worker))
            {
                var input = new AuthoringSource(source.persistentID, source.assetPath.ToString(), source.sourceBytes.ToArray());
                AuthoringChildResult[] outputs = worker.ContributeAsync(entry.id, input, m_importCancellation).GetAwaiter().GetResult();
                m_importCancellation.ThrowIfCancellationRequested();
                var writer = new AssetChildWriter(entry.id);
                try
                {
                    foreach (AuthoringChildResult output in outputs)
                    {
                        AssetObject asset;
                        if (m_types.TryResolve(new TypeRef(entry.childTypeID), out Type? type))
                        {
                            asset = (AssetObject)m_types.current.CreateInstance(type!);
                            RestoreAssetState(asset, output.state);
                        }
                        else
                        {
                            asset = new AuthoringImportTable.DetachedAsset { typeID = entry.childTypeID, state = output.state };
                        }
                        writer.Add(output.localID, asset, output.presentation, output.runtimePayload, output.deploymentScope);
                    }
                    children.AddRange(writer.Complete());
                }
                finally
                {
                    writer.Close();
                }
            }
        }
        return children;
    }

    private IEnumerable<AuthoringContributor> ChildProducers(
        AssetImporter importer,
        IAuthoringImportSource worker
    ) {
        if (worker.contributors.Count == 0)
        {
            return [];
        }
        Guid typeID = importer is AuthoringImportTable.Proxy { typeID: var id } && id != Guid.Empty
                      ? id
                      : m_types.TryGetTypeRef(importer.targetAssetType, out TypeRef type) ? type.stableID : Guid.Empty;
        return worker.contributors.Where(entry => entry.parentTypeID == typeID);
    }

    private AssetRecord[] BuildChildRecordsLocked(
        Guid parentID,
        AssetPath path,
        string sourceHash,
        string importerID,
        AssetDeploymentScope parentScope,
        IReadOnlyList<AssetChildImport> children
    ) {
        if (children.Count == 0)
        {
            return [];
        }
        var builds = new AssetRecord[children.Count];
        var assigned = new HashSet<Guid> { parentID };
        for (int i = 0; i < children.Count; i++)
        {
            AssetChildImport child = children[i];
            byte[] hash = SHA256.HashData(
                Encoding.UTF8.GetBytes($"Inno.AssetChild\n{parentID:D}\n{child.localID:D}\n{child.producerID}")
            );
            var id = new Guid(hash.AsSpan(0, 16));
            if (id == Guid.Empty || !assigned.Add(id)
                || (m_recordsByID.TryGetValue(id, out AssetRecord? existing)
                    && (existing.meta.parentPersistentId != parentID
                        || existing.meta.childLocalId != child.localID
                        || existing.meta.childProducerId != child.producerID))
            ) {
                throw new InvalidOperationException($"Child identity '{id:D}' collides at '{path}' ({child.producerID}).");
            }
            if (child.asset.identity.runtimeID is not null || !string.IsNullOrEmpty(child.asset.assetPath.localPath))
            {
                throw new InvalidOperationException($"Producer '{child.producerID}' must publish a detached child object.");
            }
            TypeRef type;
            if (child.asset is AuthoringImportTable.DetachedAsset detached)
            {
                type = new TypeRef(detached.typeID);
            }
            else if (!m_types.TryGetTypeRef(child.asset.GetType(), out type))
            {
                throw new InvalidOperationException($"Child type '{child.asset.GetType().FullName}' requires a StableTypeID.");
            }
            if (m_recordsByID.TryGetValue(id, out AssetRecord? indexed) && indexed.stableTypeID != type.stableID)
            {
                throw new InvalidOperationException($"Child '{id:D}' at '{path}' changed its stable type ({child.producerID}).");
            }
            AssetDeploymentScope scope = AssetScopeRules.CanReference(parentScope, child.deploymentScope)
                                         ? parentScope
                                         : child.deploymentScope;
            m_identities.InitializePersistentIdentity(child.asset, id);
            m_runtimeOwner.Initialize(child.asset, path, sourceHash, child.runtimePayload, false, 1);
            builds[i] = new AssetRecord
            {
                relativePath = path.ToString(),
                persistentID = id,
                stableTypeID = type.stableID,
                payload = child.runtimePayload.ToArray(),
                meta = new AssetMeta
                {
                    relativePath = path.ToString(),
                    persistentId = id,
                    parentPersistentId = parentID,
                    childProducerId = child.producerID,
                    childLocalId = child.localID,
                    childDisplayName = child.presentation.displayName,
                    childIconId = child.presentation.iconID ?? string.Empty,
                    importerId = importerID,
                    sourceHash = sourceHash,
                    stableAssetTypeId = type.stableID,
                    deploymentScope = (int)scope,
                    importStatus = (int)AssetImportStatus.Imported
                }
            };
        }
        for (int i = 0; i < children.Count; i++)
        {
            AssetChildImport child = children[i];
            var dependencies = new AssetDependencyCollection();
            AssetMeta meta = builds[i].meta;
            if (child.asset is AuthoringImportTable.DetachedAsset detached)
            {
                meta.assetStateBytes = detached.state;
                continue;
            }
            meta.assetStateBytes = m_serialization.Encode(
                writer => writer.WriteProperties(child.asset),
                m_assetSerializationContext.Create(this, dependencies)
            );
            foreach (AssetDependency dependency in dependencies.dependencies)
            {
                if (!string.IsNullOrWhiteSpace(dependency.lastKnownPath))
                {
                    ValidateSourceReferenceLocked(meta.relativePath, NormalizeRelativePath(dependency.lastKnownPath));
                }
            }
            meta.runtimeDependencies = dependencies.dependencies.Select(ToData).ToArray();
        }
        return builds;
    }

    private void StoreChildArtifactsLocked(AssetRecord[] children)
    {
        foreach (AssetRecord child in children)
        {
            var outputs = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                ["asset-state"] = child.meta.assetStateBytes
            };
            if (child.meta.deploymentScope == (int)AssetDeploymentScope.Runtime)
            {
                outputs.Add("runtime", child.payload);
            }
            string key = m_artifacts.Commit($"Inno.AssetChild:{child.persistentID:D}", outputs).value;
            child.meta.artifactKey = key;
            child.meta.lastSuccessfulArtifactKey = key;
        }
    }

    private Dictionary<Guid, AssetMeta> StageRemovedChildrenLocked(
        Guid parentID,
        AssetRecord[] children
    ) {
        var incoming = new HashSet<Guid>(children.Select(static child => child.persistentID));
        return GetChildRecordsLocked(parentID)
            .Where(child => !child.meta.isTombstone && !incoming.Contains(child.persistentID))
            .ToDictionary(static child => child.persistentID, static child => child.meta.AsMissingChild());
    }

    private void ApplyChildRecordsLocked(
        AssetRecord[] children,
        Dictionary<Guid, AssetMeta> removed
    ) {
        foreach ((Guid id, AssetMeta meta) in removed)
        {
            AssetRecord child = m_recordsByID[id];
            child.meta = meta;
            child.payload = [];
            m_runtimeGraph.ReplaceDependencies(id, []);
            if (child.asset is not null)
            {
                m_dependencyRetention.Remove(child.asset);
            }
        }
        foreach (AssetRecord child in children)
        {
            AddOrReplaceRecordLocked(child);
            UpdateGraphsLocked(child);
        }
    }

    private void StageLoadedChildrenLocked(
        AssetRecord[] children,
        Dictionary<Guid, AssetMeta> removed,
        List<Action> rollbacks
    ) {
        foreach ((Guid id, AssetMeta meta) in removed)
        {
            if (m_recordsByID[id].asset is { } canonical)
            {
                StageCanonicalLocked(canonical, meta, [], rollbacks);
            }
        }
        foreach (AssetRecord child in children)
        {
            if (m_recordsByID.GetValueOrDefault(child.persistentID)?.asset is { } canonical
                && ResolveRecordType(child) == canonical.GetType()
            ) {
                StageCanonicalLocked(canonical, child.meta, child.payload, rollbacks);
                child.asset = canonical;
            }
        }
    }

    private void RefreshLoadedChildrenLocked(AssetRecord[] children)
    {
        foreach (AssetRecord child in children)
        {
            if (child.asset is not { } canonical)
            {
                continue;
            }
            AttachDependenciesLocked(child);
            PublishReloaded(canonical);
        }
    }

    private void RelocateChildrenLocked(
        AssetRecord parent,
        string newPath
    ) {
        foreach (AssetRecord child in GetChildRecordsLocked(parent.persistentID))
        {
            child.relativePath = newPath;
            child.meta.relativePath = newPath;
            if (child.asset is not null)
            {
                m_runtimeOwner.UpdateAssetPath(child.asset, AssetPath.Parse(newPath));
            }
        }
    }

    private static AssetChildInfo CreateChildInfo(AssetRecord record)
        => new(
            record.persistentID,
            record.meta.parentPersistentId,
            AssetPath.Parse(record.relativePath),
            record.stableTypeID,
            new AssetChildPresentation(
                record.meta.childDisplayName,
                record.meta.childIconId.Length == 0 ? null : record.meta.childIconId
            )
        );
}
