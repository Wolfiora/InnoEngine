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
    /// Reconciles source files, metadata, artifacts and the in-memory catalog.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancellation for reconciliation and importer work; unpublished candidates can be discarded after it drains.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// Reconciliation or an importer observes cancellation.
    /// </exception>
    public void Rescan(CancellationToken cancellationToken = default)
        => Execute(() =>
        {
            CancellationToken previous = m_importCancellation;
            m_importCancellation = cancellationToken;
            try
            {
                RescanLocked();
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                m_importCancellation = previous;
            }
        });

    /// <summary>
    /// Applies normalized source file changes to the persistent catalog.
    /// </summary>
    /// <param name="changes">
    /// The normalized source changes.
    /// </param>
    public void ApplySourceChanges(IReadOnlyList<AssetChangedEvent> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        Execute(() => ApplySourceChangesLocked(changes));
    }

    private void RescanLocked()
    {
        m_importCancellation.ThrowIfCancellationRequested();
        bool registriesChanged = m_importerRegistryVersion != m_importers.snapshotVersion
                                 || m_buildProcessorRegistryVersion != m_buildProcessors.snapshotVersion;
        string? previousCatalog = m_scannedCatalogHash;
        m_scannedCatalogHash = null;
        List<string>? knownSources = null;
        if (!registriesChanged && !m_runtimeArtifactsOnly && m_sourceMetadataStage is null && previousCatalog is not null)
        {
            knownSources = CollectKnownSourcesLocked(previousCatalog);
        }
        if (knownSources is null)
        {
            LoadCatalogLocked();
        }
        bool releasedRetiredAssets = ReleaseRetiredCanonicalAssetsLocked();
        if (m_runtimeArtifactsOnly)
        {
            ValidateRuntimeArtifactsLocked();
            if (releasedRetiredAssets || registriesChanged)
            {
                RefreshLoadedAssetReferencesLocked();
            }
            m_importerRegistryVersion = m_importers.snapshotVersion;
            m_buildProcessorRegistryVersion = m_buildProcessors.snapshotVersion;
            return;
        }
        if (knownSources is null)
        {
            ReconcileSourceTreeLocked();
        }
        else
        {
            ReconcileKnownSourcesLocked(knownSources);
        }
        if (releasedRetiredAssets || registriesChanged)
        {
            RefreshLoadedAssetReferencesLocked();
        }
        if (knownSources is null)
        {
            CommitCatalogLocked();
        }
        EnsureReadOnlyImportsSucceededLocked();
        m_importerRegistryVersion = m_importers.snapshotVersion;
        m_buildProcessorRegistryVersion = m_buildProcessors.snapshotVersion;
        m_scannedCatalogHash = m_catalog.committedHash;
    }

    private void ReconcileSourceTreeLocked()
    {
        EnsureDirectoryMetadataLocked();
        AssetPath[] sourceFiles = m_mounts.Values
            .SelectMany(mount => Directory.GetFiles(mount.rootPath, "*", SearchOption.AllDirectories)
                .Select(path => new AssetPath(mount.id, Path.GetRelativePath(mount.rootPath, path).Replace('\\', '/'))))
            .Where(path => !IsSourceIgnored(path, isDirectory: false))
            .ToArray();
        foreach (AssetPath sourceFile in sourceFiles)
        {
            m_importCancellation.ThrowIfCancellationRequested();
            string relative = sourceFile.ToString();
            string absoluteSource = GetSourcePath(relative);
            AssetImporter? importer = m_importers.FindByPath(relative);
            if (importer is null)
            {
                TrackUnsupportedSourceLocked(relative);
                continue;
            }
            TryAssociateUntrackedRenameLocked(relative, absoluteSource);
            ReconcileFileLocked(relative, FindRecordLocked(relative));
        }

        foreach (AssetRecord record in m_recordsByPath.Values.ToArray())
        {
            if (!IsMounted(record.relativePath))
            {
                RetireUnmountedRecordLocked(record);
                continue;
            }

            if (IOFile.Exists(GetSourcePath(record.relativePath))
                || Directory.Exists(GetSourcePath(record.relativePath))
            ) {
                continue;
            }
            HandleDeletedLocked(record.relativePath);
        }
    }

    // A watcher can lag an explicit rescan or lose an entire batch. Verify the physical inventory
    // and sidecar identities before reusing the last complete scan, then check source bytes as usual.
    private List<string>? CollectKnownSourcesLocked(string previousCatalog)
    {
        try
        {
            if (!m_catalog.MatchesSnapshot(previousCatalog))
            {
                return null;
            }

            var sources = new List<string>(m_recordsByPath.Count);
            var entries = new HashSet<string>(m_recordsByPath.Keys, StringComparer.Ordinal);
            var sidecars = new HashSet<string>(StringComparer.Ordinal);
            foreach (AssetSourceMount mount in m_mounts.Values)
            {
                var root = new DirectoryInfo(mount.rootPath);
                foreach (FileSystemInfo item in root.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                {
                    m_importCancellation.ThrowIfCancellationRequested();
                    string local = Path.GetRelativePath(mount.rootPath, item.FullName).Replace('\\', '/');
                    if (item is FileInfo && local.EndsWith(META_POSTFIX, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!VerifySidecarLocked(mount, local, item.FullName, sidecars))
                        {
                            return null;
                        }
                        continue;
                    }

                    bool directory = item is DirectoryInfo;
                    var path = new AssetPath(mount.id, local);
                    if (IsSourceIgnored(path, directory))
                    {
                        continue;
                    }

                    string relative = path.ToString();
                    if (!entries.Remove(relative))
                    {
                        return null;
                    }
                    AssetRecord record = m_recordsByPath[relative];
                    if (record.meta.isDirectory != directory)
                    {
                        return null;
                    }
                    if (!directory && record.meta.importStatus == (int)AssetImportStatus.Unsupported
                        && record.persistentID == Guid.Empty && m_importers.FindByPath(relative) is null
                    ) {
                        continue;
                    }
                    if (record.meta.importStatus != (int)AssetImportStatus.Imported)
                    {
                        return null;
                    }
                    if (directory)
                    {
                        continue;
                    }
                    if (!HasCurrentImporter(record))
                    {
                        return null;
                    }
                    sources.Add(relative);
                }
            }
            if (entries.Count != 0 || m_recordsByPath.Values.Any(
                record => record.persistentID != Guid.Empty && !sidecars.Contains(record.relativePath)
            )) {
                return null;
            }
            return sources;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Full reconciliation owns diagnostics for inaccessible or concurrently replaced files.
            return null;
        }
    }

    private bool VerifySidecarLocked(
        AssetSourceMount mount,
        string local,
        string absolute,
        HashSet<string> sidecars
    ) {
        string owner = new AssetPath(mount.id, local[..^META_POSTFIX.Length]).ToString();
        return local.EndsWith(META_POSTFIX, StringComparison.Ordinal)
               && sidecars.Add(owner)
               && m_recordsByPath.TryGetValue(owner, out AssetRecord? record)
               && string.Equals(record.relativePath, owner, StringComparison.Ordinal)
               && MatchesMetadataLocked(record, IOFile.ReadAllBytes(absolute), out _);
    }

    private bool HasCurrentImporter(AssetRecord record)
        => string.Equals(
            m_importers.FindByPath(record.relativePath)?.importerID,
            record.meta.importerId,
            StringComparison.Ordinal
        );

    private void ReconcileKnownSourcesLocked(List<string> paths)
    {
        foreach (AssetRecord record in m_recordsByID.Values)
        {
            m_importCancellation.ThrowIfCancellationRequested();
            if (!record.meta.isTombstone)
            {
                record.payload = m_artifacts.Read(new AssetArtifactKey(record.meta.artifactKey), "runtime");
            }
        }

        bool stampsChanged = false;
        foreach (string path in paths)
        {
            m_importCancellation.ThrowIfCancellationRequested();
            stampsChanged |= ReconcileFileLocked(path, m_recordsByPath.GetValueOrDefault(path));
        }
        // Each import publishes its own transaction. Only stamp-only updates need a separate commit.
        if (stampsChanged)
        {
            CommitCatalogLocked();
        }
    }

    private bool ReconcileFileLocked(
        string relative,
        AssetRecord? record
    ) {
        if (record is null
            || record.asset?.isMissing == true
            || IsStale(record, out bool stampChanged)
            || (record.meta.importStatus == (int)AssetImportStatus.Imported && !m_artifacts.TryGet(
                new AssetArtifactKey(record.meta.artifactKey),
                "asset-state",
                out _
            ))
        ) {
            ImportLocked(relative);
            return false;
        }
        return stampChanged;
    }

    private bool IsMounted(string canonicalPath) => m_mounts.ContainsKey(AssetPath.Parse(canonicalPath).source);

    private void ApplySourceChangesLocked(IReadOnlyList<AssetChangedEvent> changes)
    {
        if (changes.Any(change => (
            IsSampleChangePath(change.relativePath)
            || IsSampleChangePath(change.oldRelativePath)
        ))
        ) {
            RescanLocked();
            return;
        }
        IReadOnlyDictionary<string, int> ambiguousRenames = AssociateUntrackedRenamesLocked(changes);
        foreach (AssetChangedEvent change in changes)
        {
            if (change.relativePath.EndsWith(META_POSTFIX, StringComparison.OrdinalIgnoreCase))
            {
                string ownerPath = NormalizeRelativePath(change.relativePath[..^META_POSTFIX.Length]);
                AssetRecord? owner = FindRecordLocked(ownerPath);
                if (owner is not null && !owner.meta.isDirectory && IsStale(owner, out _))
                {
                    ImportLocked(ownerPath);
                }
                continue;
            }
            if (IsInternalGeneratedPath(change.relativePath))
            {
                continue;
            }
            if (change.changeType.HasFlag(WatcherChangeTypes.Renamed))
            {
                HandleRenameLocked(change.oldRelativePath, change.relativePath);
                continue;
            }
            if (change.changeType.HasFlag(WatcherChangeTypes.Deleted))
            {
                HandleDeletedLocked(change.relativePath);
                continue;
            }
            string relative = NormalizeRelativePath(change.relativePath);
            AssetRecord? record = m_recordsByPath.GetValueOrDefault(relative);
            // A delayed watcher notification can arrive after an explicit rescan already imported the edit.
            if (record is null || record.meta.isDirectory || record.meta.importStatus != (int)AssetImportStatus.Imported
                || !HasCurrentImporter(record) || ReadMetadata(GetMetaPath(relative)) is not { } metadata
                || !MatchesMetadataLocked(record, metadata, out _)
            ) {
                ImportLocked(relative);
                continue;
            }
            if (ReconcileFileLocked(relative, record))
            {
                CommitCatalogLocked();
            }
        }
        foreach ((string path, int matchCount) in ambiguousRenames)
        {
            RecordAmbiguousRenameDiagnosticLocked(path, matchCount);
        }
    }

    private void HandleRenameLocked(
        string oldPath,
        string newPath
    ) {
        string oldNormalized = NormalizeRelativePath(oldPath);
        string newNormalized = NormalizeRelativePath(newPath);
        if (Directory.Exists(GetSourcePath(newNormalized)))
        {
            HandleDirectoryRenameLocked(oldNormalized, newNormalized);
            return;
        }
        AssetRecord? record = FindRecordLocked(oldNormalized);
        if (record is null)
        {
            ImportLocked(newNormalized);
            return;
        }
        string oldMeta = GetMetaPath(oldNormalized);
        string newMeta = GetMetaPath(newNormalized);
        if (TryReadSourceMeta(newMeta, out AssetSourceMeta targetMeta)
            && targetMeta.persistentId != record.persistentID
        ) {
            record.meta.importStatus = (int)AssetImportStatus.Conflict;
            record.meta.diagnostics =
            [
                $"Rename target '{newNormalized}' already owns persistent id "
                + $"'{targetMeta.persistentId}'."
            ];
            CommitCatalogLocked();
            return;
        }

        if (IOFile.Exists(oldMeta) && !IOFile.Exists(newMeta))
        {
            MoveGeneratedFile(oldMeta, newMeta);
        }
        m_recordsByPath.Remove(oldNormalized);
        m_importGraph.RemoveNode(oldNormalized);
        record.relativePath = newNormalized;
        record.meta.relativePath = newNormalized;
        RelocateChildrenLocked(record, newNormalized);
        AssetImporter? importer = m_importers.FindByPath(newNormalized);
        if (importer is null)
        {
            record.meta.importStatus = (int)AssetImportStatus.Unsupported;
            record.meta.diagnostics =
                [$"No importer supports '{Path.GetExtension(newNormalized)}'."];
            record.meta.importerId = string.Empty;
            record.meta.artifactKey = string.Empty;
            if (record.asset is not null)
            {
                AssetObject replaced = record.asset;
                m_runtimeOwner.Initialize(
                    replaced,
                    AssetPath.Parse(newNormalized),
                    record.meta.sourceHash,
                    ReadOnlyMemory<byte>.Empty,
                    true,
                    replaced.contentVersion + 1
                );
                m_runtimeOwner.Release(replaced);
                m_identities.Unregister(replaced);
                record.asset = null;
                PublishReloaded(replaced);
            }
        }
        else
        {
            record.meta.importStatus = (int)AssetImportStatus.Imported;
            record.meta.diagnostics = [];
            if (record.asset is not null)
            {
                m_runtimeOwner.UpdateAssetPath(record.asset, AssetPath.Parse(newNormalized));
            }
        }
        m_recordsByPath[newNormalized] = record;
        // A renamed source may deliberately carry a different importer and its matching settings.
        // The source sidecar is authoritative; cached importer state must not relabel those bytes.
        if (ReadMetadata(newMeta) is null)
        {
            WriteSourceMeta(record.meta);
        }
        UpdateGraphsLocked(record);
        CommitCatalogLocked();

        bool catalogChanged = false;
        bool stale = importer is not null && IsStale(record, out catalogChanged);
        bool scopeChanged = m_assetScopeRules.ReadPathScope(AssetPath.Parse(oldNormalized))
                            != m_assetScopeRules.ReadPathScope(AssetPath.Parse(newNormalized));
        if (importer is not null
            && (!string.Equals(importer.importerID, record.meta.importerId, StringComparison.Ordinal)
                || stale || scopeChanged)
        ) {
            ImportLocked(newNormalized);
        }
        else if (catalogChanged)
        {
            CommitCatalogLocked();
        }
    }

    private void HandleDeletedLocked(string relativePath)
    {
        string normalized = NormalizeRelativePath(relativePath);
        string prefix = normalized + "/";
        AssetRecord[] records = m_recordsByPath.Values
            .Where(record => (
                string.Equals(record.relativePath, normalized, StringComparison.OrdinalIgnoreCase)
                || record.relativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ))
            .OrderByDescending(static record => record.relativePath.Length)
            .ToArray();
        if (records.Length == 0)
        {
            return;
        }

        for (int i = 0; i < records.Length; i++)
        {
            AssetRecord record = records[i];
            string recordPath = record.relativePath;
            DeleteIfExists(GetMetaPath(recordPath));
            m_recordsByPath.Remove(recordPath);
            m_importGraph.RemoveNode(recordPath);

            if (record.persistentID == Guid.Empty)
            {
                continue;
            }

            string diagnostic = $"Source '{recordPath}' was removed.";
            RetireChildrenLocked(record.persistentID, diagnostic);
            MarkRecordMissingLocked(record, diagnostic);
            if (record.asset is not null)
            {
                PublishReloaded(record.asset);
            }
        }
        CommitCatalogLocked();
    }

    private int TryAssociateUntrackedRenameLocked(
        string relativePath,
        string absoluteSourcePath
    ) {
        if (m_recordsByPath.ContainsKey(relativePath) || IOFile.Exists(GetMetaPath(relativePath)))
        {
            return 0;
        }
        string fingerprint = ComputeSha256Hex(IOFile.ReadAllBytes(absoluteSourcePath));
        AssetRecord[] matches = m_recordsByPath.Values
            .Where(record => (
                !record.meta.isDirectory
                && !IOFile.Exists(GetSourcePath(record.relativePath))
                && string.Equals(record.meta.sourceHash, fingerprint, StringComparison.Ordinal)
            ))
            .ToArray();
        if (matches.Length == 1)
        {
            HandleRenameLocked(matches[0].relativePath, relativePath);
        }
        return matches.Length;
    }

    private IReadOnlyDictionary<string, int> AssociateUntrackedRenamesLocked(IReadOnlyList<AssetChangedEvent> changes)
    {
        var ambiguous = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < changes.Count; i++)
        {
            AssetChangedEvent change = changes[i];
            if (change.changeType.HasFlag(WatcherChangeTypes.Deleted)
                || change.changeType.HasFlag(WatcherChangeTypes.Renamed)
                || IsInternalGeneratedPath(change.relativePath)
            ) {
                continue;
            }

            string relativePath = NormalizeRelativePath(change.relativePath);
            string absolutePath = GetSourcePath(relativePath);
            if (IOFile.Exists(absolutePath))
            {
                int matches = TryAssociateUntrackedRenameLocked(relativePath, absolutePath);
                if (matches > 1)
                {
                    ambiguous[relativePath] = matches;
                }
            }
        }
        return ambiguous;
    }

    private void HandleDirectoryRenameLocked(
        string oldPath,
        string newPath
    ) {
        string oldPrefix = oldPath + "/";
        AssetRecord[] records = m_recordsByPath.Values
            .Where(record => (
                string.Equals(record.relativePath, oldPath, StringComparison.OrdinalIgnoreCase)
                || record.relativePath.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)
            ))
            .OrderBy(static record => record.relativePath.Length)
            .ToArray();
        if (records.Length == 0)
        {
            EnsureDirectoryMetadataLocked();
            CommitCatalogLocked();
            return;
        }

        string oldFolderMeta = GetMetaPath(oldPath);
        string newFolderMeta = GetMetaPath(newPath);
        if (IOFile.Exists(oldFolderMeta) && !IOFile.Exists(newFolderMeta))
        {
            MoveGeneratedFile(oldFolderMeta, newFolderMeta);
        }

        for (int i = 0; i < records.Length; i++)
        {
            AssetRecord record = records[i];
            string suffix = record.relativePath.Length == oldPath.Length
                            ? string.Empty
                            : record.relativePath[oldPath.Length..];
            string destination = newPath + suffix;
            m_recordsByPath.Remove(record.relativePath);
            m_importGraph.RemoveNode(record.relativePath);
            record.relativePath = destination;
            record.meta.relativePath = destination;
            RelocateChildrenLocked(record, destination);
            record.meta.importStatus = (int)AssetImportStatus.Imported;
            record.meta.diagnostics = [];
            if (record.asset is not null)
            {
                m_runtimeOwner.UpdateAssetPath(record.asset, AssetPath.Parse(destination));
            }
            m_recordsByPath[destination] = record;
            UpdateGraphsLocked(record);
        }
        CommitCatalogLocked();
    }

    private bool IsSourceIgnored(
        string relativePath,
        bool isDirectory
    ) => IsSourceIgnored(AssetPath.Parse(relativePath), isDirectory);

    private bool IsSourceIgnored(
        AssetPath assetPath,
        bool isDirectory
    ) {
        string localPath = assetPath.localPath;
        string[] segments = localPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length - (isDirectory ? 0 : 1); i++)
        {
            if (m_sourcePolicy.IsIgnored(segments[i], isDirectory: true))
            {
                return true;
            }
        }
        return m_sourcePolicy.IsIgnored(localPath, isDirectory);
    }

    private bool IsSampleChangePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return false;
        }
        AssetPath path = AssetPath.Parse(relativePath);
        return AssetSample.IsRoot(path) || m_assetSample.Contains(path, isDirectory: false);
    }
}
