using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.References;

using IOFile = System.IO.File;

namespace Inno.Assets.Pipeline;

public sealed partial class AssetLoader
{
    /// <summary>
    /// Imports one isolated source file into metadata and a runtime artifact.
    /// </summary>
    /// <param name="path">
    /// The isolated source path.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an importer handled the source.
    /// </returns>
    public bool Import(AssetPath path) => Execute(() => ImportLocked(NormalizeAssetPath(path), force: true));

    /// <summary>
    /// Builds and validates the requested artifact asynchronously before publishing it.
    /// </summary>
    /// <param name="definition">
    /// The build definition asset.
    /// </param>
    /// <param name="inputs">
    /// The immutable input catalog snapshots.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation for the candidate build.
    /// </param>
    /// <returns>
    /// The content-addressed output bundle key.
    /// </returns>
    public ValueTask<AssetArtifactKey> BuildAsync(
        AssetObject definition,
        IReadOnlyList<AssetInfo> inputs,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(inputs);
        Guid targetID = definition.identity.persistentID;
        string displayName = string.IsNullOrWhiteSpace(definition.assetPath.ToString())
                             ? definition.GetType().Name
                             : definition.assetPath.ToString();
        AssetArtifactKey key = Execute(() =>
        {
            try
            {
                AssetBuildProcessor processor = m_buildProcessors.Find(definition.GetType())
                                                ?? throw new InvalidOperationException(
                                                    $"No asset build processor accepts '{definition.GetType().FullName}'."
                                                );
                var output = new AssetArtifactWriter();
                processor.BuildInternalAsync(definition, inputs, output, cancellationToken)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                if (output.outputs.Count == 0)
                {
                    throw new InvalidOperationException("An asset build processor produced no outputs.");
                }
                string fingerprint = CreateBuildFingerprint(processor, definition, inputs);
                AssetArtifactKey result = m_artifacts.Commit(fingerprint, output.outputs, output.authoringOutputs);
                m_diagnostics.PublishBuild(targetID, displayName, output.diagnostics);
                return result;
            }
            catch (Exception exception)
            {
                m_diagnostics.PublishBuildFailure(targetID, displayName, exception);
                m_log.Write(LogLevel.Error, "Asset build for '{0}' failed: {1}", [displayName, exception]);
                throw;
            }
        });
        return ValueTask.FromResult(key);
    }

    private bool ImportLocked(
        string relativePath,
        bool force = false
    ) {
        if (m_activeImports.Contains(relativePath))
        {
            return true;
        }
        if (!force && IsExtensionImportUnchanged(relativePath))
        {
            return false;
        }
        if (IsSourceIgnored(relativePath, isDirectory: false))
        {
            return false;
        }
        string sourcePath = GetSourcePath(relativePath);
        if (!IOFile.Exists(sourcePath))
        {
            return false;
        }
        AssetImporter? importer = m_importers.FindByPath(relativePath);
        if (importer is null)
        {
            return false;
        }

        AssetRecord? existingRecord = FindRecordLocked(relativePath);
        AssetSourceMount sourceMount = GetMount(relativePath);
        if (sourceMount.isReadOnly && !IOFile.Exists(GetMetaPath(relativePath)))
        {
            throw new InvalidDataException(
                $"Read-only source '{relativePath}' requires a valid '{META_POSTFIX}' sidecar."
            );
        }
        Guid persistentID = existingRecord?.persistentID
                            ?? m_pendingImportIDs.GetValueOrDefault(relativePath);
        if (persistentID == Guid.Empty
            && TryReadSourceMeta(GetMetaPath(relativePath), out AssetSourceMeta sourceMeta)
        ) {
            persistentID = sourceMeta.persistentId;
            AssetRecord? sameID = FindRecordByIDWithoutLoading(persistentID);
            if (sameID is not null
                && !string.Equals(sameID.relativePath, relativePath, StringComparison.OrdinalIgnoreCase)
            ) {
                if (sameID.meta.isTombstone)
                {
                    RebindTombstoneLocked(sameID, relativePath);
                    existingRecord = sameID;
                }
                else if (sourceMount.isReadOnly)
                {
                    throw new InvalidDataException(
                        $"Read-only source '{relativePath}' duplicates persistent ID '{persistentID}'."
                    );
                }
                else
                {
                    persistentID = Guid.NewGuid();
                }
            }
        }
        if (persistentID == Guid.Empty)
        {
            persistentID = Guid.NewGuid();
        }
        m_pendingImportIDs[relativePath] = persistentID;
        m_activeImports.Add(relativePath);
        try
        {
            byte[] sourceBytes = ReadStableSourceBytes(sourcePath, out AssetSourceFileStamp sourceStamp);
            AssetImportContext? attemptedContext = null;
            try
            {
                ImportBuild build = BuildImportLocked(
                    relativePath,
                    sourceBytes,
                    importer,
                    persistentID,
                    sourceStamp,
                    context => attemptedContext = context
                );
                try
                {
                    CommitBuildLocked(build, writeSource: false, sourceBytes);
                    if (m_unavailableImports.Remove(
                        relativePath,
                        out (long generation, AssetSourceFileStamp source, AssetSourceFileStamp metadata, string kind, string id) recovered
                    )) {
                        foreach (string dependent in m_unavailableImports
                            .Where(pair => pair.Value.kind == recovered.kind && pair.Value.id == recovered.id)
                            .Select(static pair => pair.Key)
                            .ToArray()
                        ) {
                            m_unavailableImports.Remove(dependent);
                        }
                    }
                }
                finally
                {
                    m_runtimeOwner.Release(build.asset);
                }
                return true;
            }
            catch (Exception exception)
            {
                RecordImportFailureLocked(
                    relativePath,
                    sourceBytes,
                    importer,
                    persistentID,
                    exception,
                    sourceStamp,
                    attemptedContext
                );
                return false;
            }
        }
        catch (IOException exception)
        {
            RecordImportFailureLocked(relativePath, [], importer, persistentID, exception);
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            RecordImportFailureLocked(relativePath, [], importer, persistentID, exception);
            return false;
        }
        finally
        {
            m_activeImports.Remove(relativePath);
            m_pendingImportIDs.Remove(relativePath);
        }
    }

    private bool IsExtensionImportUnchanged(string relativePath)
    {
        if (!m_unavailableImports.TryGetValue(
            relativePath,
            out (long generation, AssetSourceFileStamp source, AssetSourceFileStamp metadata, string kind, string id) previous
        )
            || previous.generation != m_importers.snapshotVersion
            || !AssetSourceFileStamp.TryCapture(GetSourcePath(relativePath), out AssetSourceFileStamp sourceStamp)
            || sourceStamp != previous.source
        ) {
            return false;
        }
        AssetSourceFileStamp.TryCapture(GetMetaPath(relativePath), out AssetSourceFileStamp metadataStamp);
        if (metadataStamp != previous.metadata)
        {
            return false;
        }
        AssetRecord? record = FindRecordLocked(relativePath);
        if (record is null)
        {
            return false;
        }
        foreach (AssetImportDependencyData value in record.meta.importDependencies)
        {
            AssetImportDependencyData dependency = value;
            if (ComputeImportDependencyFingerprintLocked(ref dependency, out _) != value.fingerprint)
            {
                return false;
            }
        }
        return true;
    }

    private ImportBuild BuildImportLocked(
        string relativePath,
        byte[] sourceBytes,
        AssetImporter importer,
        Guid persistentID,
        AssetSourceFileStamp sourceStamp = default,
        Action<AssetImportContext>? onContextCreated = null
    ) {
        string sourceHash = ComputeSha256Hex(sourceBytes);
        var context = new AssetImportContext(
            relativePath,
            GetSourcePath(relativePath),
            sourceBytes,
            sourceHash,
            persistentID,
            m_types,
            m_serialization,
            this,
            (
                dependencyPath,
                dependencyType
            ) =>
            {
                string normalizedDependency = NormalizeRelativePath(dependencyPath);
                ValidateSourceReferenceLocked(relativePath, normalizedDependency);
                return LoadPathLocked(normalizedDependency, dependencyType);
            },
            sourceDependencyPath =>
            {
                string normalizedDependency = NormalizeRelativePath(sourceDependencyPath);
                ValidateSourceReferenceLocked(relativePath, normalizedDependency);
                string physicalPath = GetSourcePath(normalizedDependency);
                if (!IOFile.Exists(physicalPath))
                {
                    throw new FileNotFoundException(
                        $"Import source dependency '{normalizedDependency}' does not exist.",
                        physicalPath
                    );
                }
                return ReadStableSourceBytes(physicalPath, out _);
            },
            this
        );
        onContextCreated?.Invoke(context);
        byte[]? metadata = ReadMetadata(GetMetaPath(relativePath));
        byte[] settingsBytes = ReadImportSettingsBytes(importer, metadata);
        context.importSettings = RestoreImportSettingsLocked(importer, settingsBytes, context);
        AssetImportProduct product = importer
            .ImportInternalAsync(context, m_importCancellation)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        AssetDeploymentScope declaredScope = product.deploymentScope ?? importer.deploymentScope;
        if (!Enum.IsDefined(declaredScope))
        {
            throw new InvalidOperationException(
                $"Importer '{importer.GetType().FullName}' declares an unsupported deployment scope."
            );
        }
        bool hasRuntimeOutput = product.outputs.ContainsKey("runtime");
        if (declaredScope == AssetDeploymentScope.Runtime && !hasRuntimeOutput)
        {
            throw new InvalidOperationException(
                $"Runtime importer '{importer.GetType().FullName}' must write a 'runtime' artifact output."
            );
        }
        if (declaredScope != AssetDeploymentScope.Runtime && hasRuntimeOutput)
        {
            throw new InvalidOperationException(
                $"Authoring-only importer '{importer.GetType().FullName}' cannot write a 'runtime' artifact output."
            );
        }
        if (product.asset is AuthoringImportTable.DetachedAsset candidate && !importer.targetAssetType.IsInstanceOfType(candidate))
        {
            AssetObject target = (AssetObject)m_types.current.CreateInstance(importer.targetAssetType);
            RestoreAssetState(target, candidate.state);
            product = new AssetImportProduct(
                target,
                product.outputs,
                product.diagnostics,
                product.authoringOutputs,
                product.deploymentScope,
                product.children
            );
        }
        if (!importer.targetAssetType.IsInstanceOfType(product.asset))
        {
            throw new InvalidOperationException(
                $"Importer '{importer.GetType().FullName}' returned '{product.asset.GetType().FullName}' "
                + $"instead of '{importer.targetAssetType.FullName}'."
            );
        }
        TypeRef assetTypeRef;
        if (product.asset is AuthoringImportTable.DetachedAsset detached)
        {
            assetTypeRef = new TypeRef(detached.typeID);
        }
        else if (!m_types.TryGetTypeRef(product.asset.GetType(), out assetTypeRef))
        {
            throw new InvalidOperationException(
                $"Imported asset type '{product.asset.GetType().FullName}' requires a StableTypeID."
            );
        }

        IReadOnlyList<AssetChildImport> childImports = ContributeChildrenLocked(importer, context, product, metadata);
        AssetDependency[] runtimeDependencies = ResolveDeclaredDependenciesLocked(context);
        if (childImports.Count > 0)
        {
            m_identities.InitializePersistentIdentity(product.asset, persistentID);
        }
        AssetDeploymentScope effectiveScope = m_assetScopeRules.GetEffectiveScope(context.assetPath, declaredScope);
        AssetRecord[] children = BuildChildRecordsLocked(
            persistentID,
            context.assetPath,
            sourceHash,
            importer.importerID,
            effectiveScope,
            childImports
        );
        byte[] state = CaptureAssetState(product.asset);
        m_runtimeOwner.Initialize(
            product.asset,
            AssetPath.Parse(relativePath),
            sourceHash,
            product.runtimePayload,
            false,
            1
        );
        var outputs = new Dictionary<string, ReadOnlyMemory<byte>>(product.outputs, StringComparer.Ordinal);
        if (!outputs.TryAdd("asset-state", state))
        {
            throw new InvalidOperationException("The artifact output name 'asset-state' is reserved.");
        }
        string implementationFingerprint = GetImporterImplementationFingerprint(importer);
        var meta = new AssetMeta
        {
            persistentId = persistentID,
            relativePath = relativePath,
            sourceHash = sourceHash,
            importerId = importer.importerID,
            deploymentScope = (int)effectiveScope,
            stableAssetTypeId = assetTypeRef.stableID,
            assetStateBytes = state,
            runtimeDependencies = runtimeDependencies.Select(ToData).ToArray(),
            importDependencies = context.importDependencies
                .Select(dependency => CreateImportDependencyDataLocked(context.assetPath.ToString(), dependency))
                .ToArray(),
            importStatus = (int)AssetImportStatus.Imported,
            importerImplementationFingerprint = implementationFingerprint,
            importerSettingsHash = GetImportSettingsHash(importer, metadata),
            diagnostics = product.diagnostics.ToArray()
        };
        ApplySourceStamp(meta, sourceStamp);
        ValidateImportDependenciesLocked(meta);
        return new ImportBuild(
            meta,
            product.asset,
            product.runtimePayload.ToArray(),
            outputs,
            product.authoringOutputs,
            runtimeDependencies,
            children
        );
    }

    private void CommitBuildLocked(
        ImportBuild build,
        bool writeSource,
        byte[] sourceBytes
    ) {
        if (writeSource && m_sourceMetadataStage is not null)
        {
            throw new InvalidOperationException("An isolated Asset candidate cannot edit authoring source content.");
        }
        AssetRecord? existing = FindRecordLocked(build.meta.relativePath);
        AssetObject? canonical = existing?.asset;
        if (canonical is not null)
        {
            if (canonical.GetType() != build.asset.GetType())
            {
                AssetObject replaced = canonical;
                m_runtimeOwner.Initialize(
                    replaced,
                    AssetPath.Parse(build.meta.relativePath),
                    build.meta.sourceHash,
                    replaced.runtimePayload,
                    true,
                    replaced.contentVersion + 1
                );
                m_runtimeOwner.Release(replaced);
                m_identities.Unregister(replaced);
                existing!.asset = null;
                canonical = null;
                PublishReloaded(replaced);
            }
        }
        string sourcePath = GetSourcePath(build.meta.relativePath);
        string metaPath = GetMetaPath(build.meta.relativePath);
        FileSnapshot sourceSnapshot = CaptureFile(sourcePath);
        FileSnapshot metaSnapshot = CaptureFile(metaPath);
        Dictionary<Guid, AssetMeta> removed = StageRemovedChildrenLocked(build.meta.persistentId, build.children);
        List<Action> rollbacks = [];
        AssetMeta[] entries;
        try
        {
            if (writeSource)
            {
                WriteAtomic(sourcePath, sourceBytes);
            }
            if (!AssetSourceFileStamp.TryCapture(sourcePath, out AssetSourceFileStamp sourceStamp))
            {
                throw new IOException($"Source '{build.meta.relativePath}' changed while its import was committing.");
            }
            if (!writeSource && !SourceStampMatches(build.meta, sourceStamp))
            {
                throw new IOException($"Source '{build.meta.relativePath}' changed while its importer was running.");
            }
            ApplySourceStamp(build.meta, sourceStamp);
            if (!string.Equals(
                build.meta.importerSettingsHash,
                GetImportSettingsHash(m_importers.FindByID(build.meta.importerId)!, ReadMetadata(metaPath)),
                StringComparison.Ordinal
            )) {
                throw new IOException($"Import settings for '{build.meta.relativePath}' changed during import.");
            }
            ValidateImportDependencySnapshotsLocked(build.meta);
            AssetArtifactKey artifactKey = m_artifacts.Commit(
                CreateImportFingerprint(build.meta),
                build.outputs,
                build.authoringOutputs
            );
            build.meta.artifactKey = artifactKey.value;
            build.meta.lastSuccessfulArtifactKey = artifactKey.value;
            StoreChildArtifactsLocked(build.children);
            if (canonical is not null)
            {
                StageCanonicalLocked(canonical, build.meta, build.payload, rollbacks);
            }
            StageLoadedChildrenLocked(build.children, removed, rollbacks);
            WriteSourceMeta(build.meta);
            var replaced = new HashSet<Guid>(build.children.Select(static child => child.persistentID))
            {
                build.meta.persistentId
            };
            replaced.UnionWith(removed.Keys);
            entries = PersistCatalogLocked(
                EnumerateCatalogEntriesLocked()
                    .Where(meta => (
                        !replaced.Contains(meta.persistentId)
                        && (meta.persistentId != Guid.Empty || !string.Equals(
                            meta.relativePath,
                            build.meta.relativePath,
                            StringComparison.OrdinalIgnoreCase
                        ))
                    ))
                    .Append(build.meta)
                    .Concat(build.children.Select(static child => child.meta))
                    .Concat(removed.Values)
            );
        }
        catch (Exception failure)
        {
            List<Exception> failures = [failure];
            if (writeSource)
            {
                Compensate(() => RestoreFile(sourcePath, sourceSnapshot));
            }
            Compensate(() => RestoreFile(metaPath, metaSnapshot));
            for (int i = rollbacks.Count - 1; i >= 0; i--)
            {
                Compensate(rollbacks[i]);
            }
            if (failures.Count > 1)
            {
                throw new AggregateException("Asset import and compensation failed.", failures);
            }
            throw;

            void Compensate(Action action)
            {
                try
                {
                    action();
                }
                catch (Exception rollback)
                {
                    failures.Add(rollback);
                }
            }
        }

        AssetRecord record = existing ?? new AssetRecord();
        record.relativePath = build.meta.relativePath;
        record.persistentID = build.meta.persistentId;
        record.stableTypeID = build.meta.stableAssetTypeId;
        record.meta = build.meta;
        record.payload = build.payload;
        record.importerGeneration = m_importers.GetGeneration(build.meta.importerId);
        if (canonical is not null)
        {
            record.asset = canonical;
        }
        AddOrReplaceRecordLocked(record);
        UpdateGraphsLocked(record);
        ApplyChildRecordsLocked(build.children, removed);
        SynchronizeCatalogDiagnostics(entries);
        foreach (Guid id in removed.Keys)
        {
            AssetRecord child = m_recordsByID[id];
            if (child.asset is not null)
            {
                PublishReloaded(child.asset);
            }
        }
        RefreshLoadedChildrenLocked(build.children);
        if (canonical is not null)
        {
            AttachDependenciesLocked(record);
            PublishReloaded(canonical);
        }
    }

    private void StageCanonicalLocked(
        AssetObject asset,
        AssetMeta meta,
        byte[] payload,
        List<Action> rollbacks
    ) {
        byte[] previousState = CaptureAssetState(asset);
        byte[] previousPayload = asset.runtimePayload.ToArray();
        AssetPath previousPath = asset.assetPath;
        string previousHash = m_runtimeOwner.GetSourceHash(asset);
        long previousVersion = asset.contentVersion;
        bool previousMissing = asset.isMissing;
        rollbacks.Add(() => RestoreAssetState(asset, previousState));
        if (!meta.isTombstone)
        {
            RestoreAssetState(asset, meta.assetStateBytes);
        }
        m_runtimeOwner.Initialize(
            asset,
            AssetPath.Parse(meta.relativePath),
            meta.sourceHash,
            payload,
            meta.isTombstone,
            previousVersion + 1
        );
        rollbacks[^1] = () => RestoreCanonical(
            asset,
            previousState,
            previousPayload,
            previousPath.ToString(),
            previousHash,
            previousMissing,
            previousVersion
        );
    }

    private readonly record struct ImportBuild(
        AssetMeta meta,
        AssetObject asset,
        byte[] payload,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> outputs,
        IReadOnlySet<string> authoringOutputs,
        AssetDependency[] dependencies,
        AssetRecord[] children
    );
}
