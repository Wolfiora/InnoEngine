using System;
using System.Buffers.Binary;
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
    private readonly AssetSample m_assetSample = new();

    /// <summary>
    /// Writes a source-free runtime catalog and its exact immutable artifact closure.
    /// </summary>
    /// <param name="destinationLibraryRoot">
    /// Empty destination that becomes the deployed content root.
    /// </param>
    /// <returns>
    /// Counts and source identities for the exported runtime snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when runtime artifacts are incomplete, a deployed reference is authoring-only,
    /// or a transitive authoring input has failed or become stale.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when the destination is not empty or content cannot be copied.
    /// </exception>
    public AssetRuntimeContentInfo ExportRuntimeArtifacts(string destinationLibraryRoot)
        => ExportRuntimeArtifacts(destinationLibraryRoot, CancellationToken.None);

    /// <summary>
    /// Exports the validated runtime artifact closure while observing cooperative cancellation between files.
    /// </summary>
    /// <param name="destinationLibraryRoot">
    /// The empty directory that receives the runtime-only asset database.
    /// </param>
    /// <param name="cancellationToken">
    /// The token checked before every artifact file is copied.
    /// </param>
    /// <returns>
    /// Counts and source identities represented by the exported snapshot.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when artifacts are incomplete or transitive source inputs no longer certify the imported snapshot.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested before the snapshot finishes.
    /// </exception>
    public AssetRuntimeContentInfo ExportRuntimeArtifacts(
        string destinationLibraryRoot,
        CancellationToken cancellationToken
    ) => Execute(() => WriteRuntimeArtifacts(destinationLibraryRoot, cancellationToken: cancellationToken).content!);

    internal AssetRuntimeContentInfo ExportRuntimeArtifacts(
        string destinationLibraryRoot,
        SerializationGeneration serialization,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        return WriteRuntimeArtifacts(destinationLibraryRoot, serialization, cancellationToken: cancellationToken).content!;
    }

    internal string ExportRuntimeArtifactsIfChanged(
        string destinationLibraryRoot,
        string? existingIdentity,
        SerializationGeneration serialization,
        CancellationToken cancellationToken
    ) => WriteRuntimeArtifacts(
        destinationLibraryRoot,
        serialization,
        identify: true,
        existingIdentity: existingIdentity,
        cancellationToken: cancellationToken
    ).identity!;

    private (AssetRuntimeContentInfo? content, string? identity) WriteRuntimeArtifacts(
        string destinationLibraryRoot,
        SerializationGeneration? serialization = null,
        bool identify = false,
        string? existingIdentity = null,
        CancellationToken cancellationToken = default
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationLibraryRoot);
        string destination = Path.GetFullPath(destinationLibraryRoot);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
        {
            throw new IOException("Runtime asset content destination must be empty.");
        }
        using var pins = new LifetimeScope();
        // Snapshot catalog values and retain immutable bundles before releasing the loader gate.
        (byte[][] metadata, string[] keys) = Execute(() => CaptureRuntimeExportLocked(pins, serialization, cancellationToken));
        string? identity = identify ? IdentifyRuntimeContent(metadata, cancellationToken) : null;
        if (identity is not null && string.Equals(existingIdentity, identity, StringComparison.Ordinal))
        {
            return (null, identity);
        }

        Directory.CreateDirectory(destination);
        AssetCatalogStore catalog = serialization is null
                                    ? new AssetCatalogStore(destination, m_serialization)
                                    : new AssetCatalogStore(destination, serialization);
        var destinationArtifacts = new AssetArtifactStore(destination, m_serialization);
        var projectedKeys = new Dictionary<string, AssetArtifactKey>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            projectedKeys.Add(
                key,
                m_artifacts.ExportRuntime(new AssetArtifactKey(key), destinationArtifacts, serialization, cancellationToken)
            );
        }
        List<AssetMeta> deployed = [];
        var entries = new List<AssetRuntimeEntry>(metadata.Length);
        foreach (byte[] bytes in metadata)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetMeta meta = serialization is null
                             ? m_serialization.Deserialize<AssetMeta>(bytes)
                             : serialization.Deserialize<AssetMeta>(bytes);
            var entry = new AssetRuntimeEntry(
                AssetPath.Parse(meta.relativePath),
                meta.persistentId,
                meta.stableAssetTypeId,
                new AssetArtifactKey(meta.artifactKey)
            );
            entries.Add(entry);
            meta.artifactKey = projectedKeys[meta.artifactKey].value;
            meta.lastSuccessfulArtifactKey = meta.artifactKey;
            meta.importDependencies = [];
            deployed.Add(meta);
        }
        catalog.Commit(deployed.ToArray());
        long totalBytes = Directory
            .EnumerateFiles(Path.Combine(destination, "AssetDatabase"), "*", SearchOption.AllDirectories)
            .Sum(static path => new FileInfo(path).Length);
        totalBytes += Directory.EnumerateFiles(destinationArtifacts.root, "*", SearchOption.AllDirectories)
            .Sum(static path => new FileInfo(path).Length);

        AssetSourceID[] sources = entries
            .Select(static entry => entry.path.source)
            .Append(AssetSourceID.project)
            .Distinct()
            .OrderBy(static source => source.value, StringComparer.Ordinal)
            .ToArray();
        foreach (AssetSourceID source in sources)
        {
            Directory.CreateDirectory(Path.Combine(destination, "Sources", source.value));
        }
        var content = new AssetRuntimeContentInfo(sources, entries.ToArray(), keys.Length, totalBytes);
        return (content, identity);
    }

    private (byte[][] metadata, string[] keys) CaptureRuntimeExportLocked(
        LifetimeScope pins,
        SerializationGeneration? serialization,
        CancellationToken cancellationToken
    ) {
        AssetRecord[] imported = m_recordsByID.Values
            .Where(record => (
                !record.meta.isDirectory
                && !record.meta.isTombstone
                && !m_assetSample.IsRuntimeExcluded(AssetPath.Parse(record.relativePath), isDirectory: false)
                && (record.meta.importStatus == (int)AssetImportStatus.Imported
                    || !string.IsNullOrEmpty(record.meta.artifactKey)
                    || (!string.IsNullOrEmpty(record.meta.importerId)
                        && record.meta.importStatus is (int)AssetImportStatus.Pending or (int)AssetImportStatus.Failed))
            ))
            .OrderBy(static record => record.relativePath, StringComparer.Ordinal)
            .ThenBy(static record => record.persistentID)
            .ToArray();
        AssetRecord? invalidScope = imported.FirstOrDefault(static record =>
            !Enum.IsDefined((AssetDeploymentScope)record.meta.deploymentScope));
        if (invalidScope is not null)
        {
            throw new InvalidOperationException(
                $"Asset '{invalidScope.relativePath}' has an invalid deployment scope."
            );
        }
        AssetRecord[] exported = imported
            .Where(record => AssetScopeRules.CanReference(
                AssetDeploymentScope.Runtime,
                m_assetScopeRules.GetEffectiveScope(AssetPath.Parse(record.relativePath), (AssetDeploymentScope)record.meta.deploymentScope)
            ))
            .ToArray();
        var validated = new HashSet<Guid>();
        foreach (AssetRecord record in exported)
        {
            ValidateExportInputsLocked(record, record.relativePath, validated, cancellationToken);
        }
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        foreach (AssetRecord record in exported)
        {
            if (!keys.Add(record.meta.artifactKey))
            {
                continue;
            }
            var key = new AssetArtifactKey(record.meta.artifactKey);
            if (!m_artifacts.TryGet(key, "asset-state", serialization, out _)
                || !m_artifacts.TryResolveOutput(key, "runtime", serialization, out AssetArtifactInfo? artifact, out string? path)
                || artifact is null || path is null
            ) {
                throw new InvalidOperationException(
                    $"Asset '{record.relativePath}' has no complete runtime artifact bundle '{key}'."
                );
            }
            pins.Own(m_artifactRetention.Retain(artifact, AssetArtifactStore.CreateReadFactory(artifact, path)));
        }
        HashSet<Guid> exportedIDs = exported
            .Select(static record => record.persistentID)
            .ToHashSet();
        foreach (AssetRecord record in exported)
        {
            AssetDependencyData unavailable = record.meta.runtimeDependencies
                .FirstOrDefault(dependency => !exportedIDs.Contains(dependency.persistentId));
            if (unavailable.persistentId != Guid.Empty)
            {
                throw new InvalidOperationException(
                    $"Runtime asset '{record.relativePath}' depends on non-runtime asset "
                    + $"'{unavailable.lastKnownPath}'."
                );
            }
        }

        var metadata = new byte[exported.Length][];
        for (int i = 0; i < exported.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AssetMeta meta = exported[i].meta;
            metadata[i] = serialization is null ? m_serialization.Serialize(meta) : serialization.Serialize(meta);
        }
        return (metadata, keys.ToArray());
    }

    private void ValidateExportInputsLocked(
        AssetRecord record,
        string dependencyChain,
        HashSet<Guid> validated,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!validated.Add(record.persistentID))
        {
            return;
        }
        if (record.meta.isTombstone || record.meta.importStatus != (int)AssetImportStatus.Imported)
        {
            throw new InvalidOperationException(
                $"Runtime export requires successful current inputs: {dependencyChain}. "
                + $"Status: {(AssetImportStatus)record.meta.importStatus}. "
                + string.Join(" | ", record.meta.diagnostics)
            );
        }
        if (record.meta.parentPersistentId != Guid.Empty)
        {
            if (!m_recordsByID.TryGetValue(record.meta.parentPersistentId, out AssetRecord? parent))
            {
                throw new InvalidOperationException($"Runtime export has a missing source: {dependencyChain}.");
            }
            ValidateExportInputsLocked(parent, dependencyChain, validated, cancellationToken);
            return;
        }

        // Validate authoring inputs as well as deployed references. Editor last-good artifacts
        // remain available, but must never certify a build of failed or stale source content.
        foreach (AssetImportDependencyData dependency in record.meta.importDependencies)
        {
            if ((AssetImportDependencyKind)dependency.kind != AssetImportDependencyKind.Artifact)
            {
                continue;
            }
            if (!Guid.TryParse(dependency.key, out Guid id)
                || !m_recordsByID.TryGetValue(id, out AssetRecord? input)
            ) {
                throw new InvalidOperationException(
                    $"Runtime export has a missing artifact input: {dependencyChain} -> {dependency.key}."
                );
            }
            ValidateExportInputsLocked(input, $"{dependencyChain} -> {input.relativePath}", validated, cancellationToken);
        }
        // Do not reimport here: target compilation may already have captured this generation.
        // A source change during the build must reject the snapshot, not mix two generations.
        if (IsStale(record, out _))
        {
            throw new InvalidOperationException(
                $"Runtime export has stale source inputs: {dependencyChain}. Reimport current sources and rebuild."
            );
        }
    }

    private void ValidateRuntimeArtifactsLocked()
    {
        foreach (AssetRecord record in m_recordsByID.Values)
        {
            if (!IsMounted(record.relativePath))
            {
                throw new InvalidDataException(
                    $"Runtime asset '{record.relativePath}' references an undeclared source mount."
                );
            }
            if (record.meta.isDirectory || record.meta.isTombstone)
            {
                continue;
            }
            if (record.meta.deploymentScope != (int)AssetDeploymentScope.Runtime)
            {
                throw new InvalidDataException(
                    $"Runtime catalog contains authoring-only asset '{record.relativePath}'."
                );
            }
            if (record.meta.importStatus != (int)AssetImportStatus.Imported)
            {
                throw new InvalidDataException(
                    $"Runtime asset '{record.relativePath}' was not successfully imported before export."
                );
            }
            var key = new AssetArtifactKey(record.meta.artifactKey);
            if (!m_artifacts.TryGet(key, "asset-state", out _)
                || !m_artifacts.TryGet(key, "runtime", out _)
            ) {
                throw new InvalidDataException(
                    $"Runtime asset '{record.relativePath}' has an incomplete artifact bundle '{key}'."
                );
            }
        }
    }

    private void EnsureReadOnlyImportsSucceededLocked()
    {
        AssetRecord[] failed = m_recordsByPath.Values
            .Where(record => (
                GetMount(record.relativePath).isReadOnly
                && record.meta.importStatus is (int)AssetImportStatus.Failed
                   or (int)AssetImportStatus.Conflict
            ))
            .OrderBy(static record => record.relativePath, StringComparer.Ordinal)
            .ToArray();
        if (failed.Length == 0)
        {
            return;
        }

        string details = string.Join(
            "; ",
            failed.Select(record => $"{record.relativePath}: {string.Join(" | ", record.meta.diagnostics)}")
        );
        throw new InvalidDataException($"Read-only Asset Source candidate contains failed imports: {details}");
    }

    private static string IdentifyRuntimeContent(
        byte[][] metadata,
        CancellationToken cancellationToken
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (byte[] bytes in metadata)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
