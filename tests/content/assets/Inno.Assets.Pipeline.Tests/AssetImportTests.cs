using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Serialization.DotNet;
using Inno.Content;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Testing.Content;
using Inno.Testing.Diagnostics;

namespace Inno.Assets.Pipeline.Tests;

public sealed class AssetImportTests : AssetLoaderFixture
{
    [Fact]
    public void DuplicateChildIdentityRejectsImportAndRetainsLastGoodPrimary()
    {
        using var workspace = new TestWorkspace();
        var path = new AssetPath(new AssetSourceID(), "sample.childasset");
        workspace.WriteText("sample.childasset", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        MutableAsset primary = Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset)));
        Assert.Equal("one", primary.value);
        AssetChildInfo original = Assert.Single(loader.GetChildren(primary.identity.persistentID));

        workspace.WriteText("sample.childasset", "duplicate");

        Assert.False(loader.Import(path));
        Assert.Same(primary, loader.Load(path, typeof(MutableAsset)));
        Assert.Equal("one", primary.value);
        Assert.Equal(original, Assert.Single(loader.GetChildren(primary.identity.persistentID)));
        Assert.True(loader.TryGetInfo(path, out AssetInfo? info));
        Assert.Contains(info!.diagnostics, value => value.Contains("duplicate child identity", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Catalog.journal")]
    [InlineData("Catalog.snapshot")]
    public void CatalogWriteFailureDoesNotPublishCandidateChildren(string blockedFile)
    {
        using var workspace = new TestWorkspace();
        var path = new AssetPath(new AssetSourceID(), "sample.childasset");
        workspace.WriteText("sample.childasset", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        MutableAsset primary = Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset)));
        AssetChildInfo original = Assert.Single(loader.GetChildren(primary.identity.persistentID));
        MutableAsset child = Assert.IsType<MutableAsset>(loader.Load(original.persistentID, typeof(MutableAsset)));
        string catalogRoot = Path.Combine(workspace.libraryRoot, "AssetDatabase");
        string blockedPath = Path.Combine(catalogRoot, blockedFile);
        if (File.Exists(blockedPath))
        {
            File.Move(blockedPath, blockedPath + ".last-good");
        }
        Directory.CreateDirectory(blockedPath);
        workspace.WriteText("sample.childasset", "two");

        Assert.NotNull(Record.Exception(() => loader.Import(path)));
        Assert.Equal(original, Assert.Single(loader.GetChildren(primary.identity.persistentID)));
        Assert.Equal("one", primary.value);
        Assert.Equal("child:one", child.value);
        Assert.False(File.Exists(Path.Combine(catalogRoot, "Catalog.journal")));
    }

    [Fact]
    public void ChildReloadFailureRetainsLastGoodGeneration()
    {
        using var workspace = new TestWorkspace();
        var path = new AssetPath(new AssetSourceID(), "sample.childasset");
        workspace.WriteText("sample.childasset", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        MutableAsset primary = Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset)));
        AssetChildInfo original = Assert.Single(loader.GetChildren(primary.identity.persistentID));
        MutableAsset child = Assert.IsType<MutableAsset>(loader.Load(original.persistentID, typeof(MutableAsset)));
        child.rejectPayloadChanges = true;
        workspace.WriteText("sample.childasset", "two");

        Assert.False(loader.Import(path));
        Assert.Equal(original, Assert.Single(loader.GetChildren(primary.identity.persistentID)));
        Assert.Equal("one", primary.value);
        Assert.Equal("child:one", child.value);
    }

    [Fact]
    public void ChildrenKeepIdentityAcrossReimportAndRestartAndAreNotFiles()
    {
        using var workspace = new TestWorkspace();
        var path = new AssetPath(new AssetSourceID(), "sample.childasset");
        workspace.WriteText("sample.childasset", "one");
        Guid primaryID;
        Guid childID;
        using (AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs))
        {
            MutableAsset primary = Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset)));
            primaryID = primary.identity.persistentID;
            AssetChildInfo child = Assert.Single(loader.GetChildren(primaryID));
            childID = child.persistentID;
            Assert.NotEqual(primaryID, childID);
            Assert.Equal(path, child.sourcePath);
            MutableAsset canonical = Assert.IsType<MutableAsset>(loader.Load(childID, typeof(MutableAsset)));
            Assert.Equal("child:one", canonical.value);
            Assert.Same(primary, loader.Load(path, typeof(MutableAsset)));
            Assert.False(loader.Save(canonical));

            workspace.WriteText("sample.childasset", "renamed");
            Assert.True(loader.Import(path));
            AssetChildInfo renamed = Assert.Single(loader.GetChildren(primaryID));
            Assert.Equal(childID, renamed.persistentID);
            Assert.Equal("renamed", renamed.presentation.displayName);
            Assert.Same(canonical, loader.Load(childID, typeof(MutableAsset)));
            Assert.Equal("child:renamed", canonical.value);
        }
        using AssetLoader reopened = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        AssetChildInfo restored = Assert.Single(reopened.GetChildren(primaryID));
        Assert.Equal(childID, restored.persistentID);
        MutableAsset loaded = Assert.IsType<MutableAsset>(reopened.Load(childID, typeof(MutableAsset)));
        Assert.Equal("child:renamed", loaded.value);

        workspace.WriteText("sample.childasset", "removed");
        Assert.True(reopened.Import(path));
        Assert.Empty(reopened.GetChildren(primaryID));
        Assert.True(loaded.isMissing);
        Assert.NotSame(loaded, reopened.Load(path, typeof(MutableAsset)));
    }

    [Fact]
    public void ReadOnlyImportFailureDoesNotRewriteMetadataOrThrowAgainWhileRecordingFailure()
    {
        using var workspace = new TestWorkspace();
        using var package = new TestWorkspace();
        package.WriteText("README.md", "Documentation");
        byte[] metadata = m_serialization.Serialize(new MountedSourceMetadata
        {
            persistentId = Guid.NewGuid(),
            sourceKind = (int)AssetSourceKind.File,
            importerId = "tests.unavailable.importer"
        });
        File.WriteAllBytes(package.SourcePath("README.md.imeta"), metadata);
        var source = new AssetSourceID("tests.readonly");
        using var loader = new AssetLoader(
            m_types,
            m_serialization,
            m_identities,
            m_diagnostics,
            m_logs,
            [
                new AssetSourceMount(new AssetSourceID(), workspace.assetRoot, false),
                new AssetSourceMount(source, package.assetRoot, true)
            ],
            workspace.libraryRoot
        );

        Assert.False(loader.Import(new AssetPath(source, "README.md")));
        Assert.Equal(metadata, File.ReadAllBytes(package.SourcePath("README.md.imeta")));
        Assert.True(loader.TryGetInfo(new AssetPath(source, "README.md"), out AssetInfo? failure));
        Assert.Equal(AssetImportStatus.Failed, failure!.status);
        Assert.Contains(failure.diagnostics, value => value.Contains("Read-only source metadata", StringComparison.Ordinal));
    }

    [Fact]
    public void ImportWritesCacheWithoutCreatingCanonicalInstance()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Config/game.txt", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);

        Assert.True(loader.Import(new AssetPath(new AssetSourceID(), "Config/game.txt")));
        Assert.True(File.Exists(workspace.SourcePath("Config/game.txt.imeta")));
        Assert.True(loader.TryGetPersistentID(new AssetPath(new AssetSourceID(), "Config/game.txt"), out Guid persistentID));
        Assert.NotEqual(Guid.Empty, persistentID);
        Assert.True(loader.TryGetArtifact(persistentID, "runtime", out AssetArtifactInfo? artifact));
        Assert.NotNull(artifact);
        using ArtifactLease imported = loader.AcquireArtifact(persistentID, "runtime");
        Assert.NotEmpty(imported.ReadAllBytes());
        Assert.True(loader.TryGetAssetType(new AssetPath(new AssetSourceID(), "Config/game.txt"), out Type? assetType));
        Assert.Equal(typeof(TextAsset), assetType);
        Assert.Empty(loader.GetLoadedPaths());
    }

    [Fact]
    public void PathAndPersistentIDLoadsReturnCanonicalInstance()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Text/shared.txt", "shared");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);

        TextAsset byPath = Assert.IsType<TextAsset>(loader.Load(new AssetPath(new AssetSourceID(), "Text/shared.txt"), typeof(TextAsset)));
        TextAsset byID = Assert.IsType<TextAsset>(loader.Load(byPath.identity.persistentID, typeof(TextAsset)));

        Assert.Same(byPath, byID);
        Assert.Equal(new[] { new AssetPath(new AssetSourceID(), "Text/shared.txt") }, loader.GetLoadedPaths());
    }

    [Fact]
    public void BlockedSourceVerificationRetainsLastGoodArtifactAndReportsImportFailure()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Text/cached.txt", "cached");
        using (AssetLoader first = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs))
        {
            first.Rescan();
        }
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        loader.Rescan();
        using var sourceLock = new FileStream(
            workspace.SourcePath("Text/cached.txt"),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None
        );

        TextAsset asset = Assert.IsType<TextAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Text/cached.txt"), typeof(TextAsset))
        );

        Assert.Equal("cached", asset.content);
        Assert.True(loader.TryGetInfo(new AssetPath(new AssetSourceID(), "Text/cached.txt"), out AssetInfo? info));
        Assert.Equal(AssetImportStatus.Failed, info!.status);
        Assert.Contains(info.diagnostics, diagnostic => diagnostic.Contains("IOException", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangedStampWithEqualContentDoesNotReimportCanonicalAsset()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Text/touched.txt", "value");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        TextAsset before = Assert.IsType<TextAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Text/touched.txt"), typeof(TextAsset))
        );
        long version = before.contentVersion;
        string sourcePath = workspace.SourcePath("Text/touched.txt");
        File.SetLastWriteTimeUtc(sourcePath, File.GetLastWriteTimeUtc(sourcePath).AddSeconds(1));

        TextAsset after = Assert.IsType<TextAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Text/touched.txt"), typeof(TextAsset))
        );

        Assert.Same(before, after);
        Assert.Equal(version, after.contentVersion);
    }

    [Fact]
    public void BlockedDependencyVerificationRetainsLastGoodArtifactAndReportsImportFailure()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Import/schema.inc", "schema");
        workspace.WriteText("Import/root.importgraph", "Import/schema.inc");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        Assert.True(loader.Import(new AssetPath(new AssetSourceID(), "Import/root.importgraph")));
        using var sourceLock = new FileStream(
            workspace.SourcePath("Import/schema.inc"),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None
        );

        ImportGraphAsset asset = Assert.IsType<ImportGraphAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Import/root.importgraph"), typeof(ImportGraphAsset))
        );

        Assert.False(asset.isMissing);
        Assert.True(loader.TryGetInfo(new AssetPath(new AssetSourceID(), "Import/root.importgraph"), out AssetInfo? info));
        Assert.Equal(AssetImportStatus.Failed, info!.status);
    }

    [Fact]
    public async Task ConcurrentAsyncLoadsShareImportAndCancellationOnlyCancelsOneWaiter()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Slow/item.slowasset", "value");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        using var cancellation = new CancellationTokenSource();

        ValueTask<AssetObject?> first = loader.LoadAsync(new AssetPath(new AssetSourceID(), "Slow/item.slowasset"), typeof(SlowAsset));
        Assert.True(SlowAssetImporter.IMPORT_STARTED.Wait(TimeSpan.FromSeconds(3)));
        ValueTask<AssetObject?> second = loader.LoadAsync(
            new AssetPath(new AssetSourceID(), "Slow/item.slowasset"),
            typeof(SlowAsset),
            cancellation.Token
        );
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await second);
        SlowAssetImporter.ALLOW_IMPORT.Set();
        SlowAsset loaded = Assert.IsType<SlowAsset>(await first);

        Assert.Equal("value", loaded.value);
        Assert.Equal(1, SlowAssetImporter.importCount);
    }

    [Fact]
    public void ChangedDependencyWithPreservedTimestampReimportsTheCanonicalAsset()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Import/schema.inc", "first");
        workspace.WriteText("Import/root.importgraph", "Import/schema.inc");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        ImportGraphAsset before = Assert.IsType<ImportGraphAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Import/root.importgraph"), typeof(ImportGraphAsset))
        );
        long version = before.contentVersion;
        string dependency = workspace.SourcePath("Import/schema.inc");
        DateTime timestamp = File.GetLastWriteTimeUtc(dependency);
        workspace.WriteText("Import/schema.inc", "other");
        File.SetLastWriteTimeUtc(dependency, timestamp);

        ImportGraphAsset after = Assert.IsType<ImportGraphAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Import/root.importgraph"), typeof(ImportGraphAsset))
        );

        Assert.Same(before, after);
        Assert.Equal(version + 1, after.contentVersion);
        Assert.False(after.isMissing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WarmRescanReconcilesSameStampEditOnceBeforeDelayedWatcherEvent(bool atomicReplace)
    {
        using var workspace = new TestWorkspace();
        const string PATH = "Text/edit.mutableasset";
        workspace.WriteText(PATH, "one");
        workspace.WriteText("Text/unchanged.mutableasset", "stable");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        loader.Rescan();
        var path = new AssetPath(new AssetSourceID(), PATH);
        MutableAsset asset = Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset)));
        Guid persistentID = asset.identity.persistentID;
        string catalog = Path.Combine(workspace.libraryRoot, "AssetDatabase", "Catalog.snapshot");
        byte[] snapshot = File.ReadAllBytes(catalog);
        int imports = MutableAssetImporter.attempts;

        loader.Rescan();
        Assert.Equal(snapshot, File.ReadAllBytes(catalog));
        Assert.Equal(imports, MutableAssetImporter.attempts);

        string source = workspace.SourcePath(PATH);
        DateTime timestamp = File.GetLastWriteTimeUtc(source);
        if (atomicReplace)
        {
            string temporary = source + ".tmp";
            File.WriteAllText(temporary, "two");
            File.SetLastWriteTimeUtc(temporary, timestamp);
            File.Move(temporary, source, overwrite: true);
        }
        else
        {
            workspace.WriteText(PATH, "two");
            File.SetLastWriteTimeUtc(source, timestamp);
        }
        loader.Rescan();
        Assert.Equal("two", asset.value);
        Assert.Equal(persistentID, asset.identity.persistentID);
        Assert.Equal(imports + 1, MutableAssetImporter.attempts);
        byte[] updated = File.ReadAllBytes(catalog);
        Assert.NotEqual(snapshot, updated);

        loader.ApplySourceChanges([new AssetChangedEvent(PATH, WatcherChangeTypes.Changed)]);
        Assert.Equal(imports + 1, MutableAssetImporter.attempts);
        Assert.Equal(updated, File.ReadAllBytes(catalog));

        workspace.WriteText(PATH, "six");
        File.SetLastWriteTimeUtc(source, timestamp);
        loader.ApplySourceChanges([new AssetChangedEvent(PATH, WatcherChangeTypes.Changed)]);
        Assert.Equal("six", asset.value);
        Assert.Equal(imports + 2, MutableAssetImporter.attempts);
    }

    [Fact]
    public void CompilationSnapshotKeepsCommittedIdentityUntilSidecarReconciliation()
    {
        using var workspace = new TestWorkspace();
        var path = new AssetPath(new AssetSourceID(), "sample.txt");
        workspace.WriteText("sample.txt", "one");
        using var pipeline = new AssetPipeline(
            m_modules,
            m_types,
            m_serialization,
            m_identities,
            m_diagnostics,
            m_logs,
            new AssetPipelineOptions(workspace.assetRoot, workspace.libraryRoot)
        );
        IAssetSourceSnapshot snapshot = pipeline;
        Assert.True(snapshot.TryGetInfo(path, out AssetInfo? original));
        Guid replacement = Guid.NewGuid();
        byte[] metadata = m_serialization.Serialize(new MountedSourceMetadata
        {
            persistentId = replacement,
            sourceKind = (int)AssetSourceKind.File,
            importerId = original!.importerID
        });
        File.WriteAllBytes(workspace.SourcePath("sample.txt.imeta"), metadata);

        Assert.True(snapshot.TryGetInfo(path, out AssetInfo? captured));
        Assert.Equal(original.persistentID, captured!.persistentID);
        Assert.Equal(original.artifactKey, captured.artifactKey);
        Assert.True(pipeline.TryGetInfo(path, out AssetInfo? reconciled));
        Assert.Equal(replacement, reconciled!.persistentID);
        Assert.True(snapshot.TryGetInfo(path, out AssetInfo? updated));
        Assert.Equal(replacement, updated!.persistentID);
    }

    [Fact]
    public void WatcherReimportsEditedSourceWithoutReplacingUnchangedSidecarOrEntry()
    {
        using var workspace = new TestWorkspace();
        const string PATH = "Text/edit.mutableasset";
        workspace.WriteText(PATH, "one");
        using (AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs))
        {
            loader.Rescan();
        }
        string metadata = workspace.SourcePath(PATH + ".imeta");
        File.SetLastWriteTimeUtc(metadata, DateTime.UtcNow.AddDays(-1));
        DateTime timestamp = File.GetLastWriteTimeUtc(metadata);
        byte[] sidecar = File.ReadAllBytes(metadata);
        using var pipeline = new AssetPipeline(
            m_modules,
            m_types,
            m_serialization,
            m_identities,
            m_diagnostics,
            m_logs,
            new AssetPipelineOptions(workspace.assetRoot, workspace.libraryRoot) { fileWatcherFlushDelayMs = 20 }
        );
        var path = new AssetPath(new AssetSourceID(), PATH);
        MutableAsset asset = Assert.IsType<MutableAsset>(pipeline.Load(path, typeof(MutableAsset)));
        Assert.True(pipeline.TryGetFileSystemEntry(path, out AssetFileEntry entry));

        foreach (string value in new[] { "two", "six" })
        {
            workspace.WriteText(PATH, value);
            Assert.True(
                SpinWait.SpinUntil(() =>
                {
                    pipeline.Update();
                    return asset.value == value;
                }, TimeSpan.FromSeconds(5))
            );

            Assert.True(pipeline.TryGetFileSystemEntry(path, out AssetFileEntry current));
            Assert.Same(entry, current);
            Assert.Equal(sidecar, File.ReadAllBytes(metadata));
            Assert.Equal(timestamp, File.GetLastWriteTimeUtc(metadata));
        }
    }

    [Fact]
    public void WarmRescanDiscoversChangedDependencyRenameAndRemovalWithoutEvents()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("schema.inc", "first");
        workspace.WriteText("root.importgraph", "schema.inc");
        workspace.WriteText("old.txt", "unique");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        loader.Rescan();
        var graphPath = new AssetPath(new AssetSourceID(), "root.importgraph");
        var oldPath = new AssetPath(new AssetSourceID(), "old.txt");
        ImportGraphAsset graph = Assert.IsType<ImportGraphAsset>(loader.Load(graphPath, typeof(ImportGraphAsset)));
        TextAsset text = Assert.IsType<TextAsset>(loader.Load(oldPath, typeof(TextAsset)));
        Guid persistentID = text.identity.persistentID;
        long version = graph.contentVersion;
        loader.Rescan();

        string dependency = workspace.SourcePath("schema.inc");
        DateTime timestamp = File.GetLastWriteTimeUtc(dependency);
        workspace.WriteText("schema.inc", "other");
        File.SetLastWriteTimeUtc(dependency, timestamp);
        loader.Rescan();
        Assert.Equal(version + 1, graph.contentVersion);

        workspace.Move("old.txt", "new.txt");
        loader.Rescan();
        Assert.Equal("new.txt", text.assetPath.ToString());
        Assert.Equal(persistentID, text.identity.persistentID);
        Assert.False(loader.TryGetInfo(oldPath, out _));

        workspace.DeleteSource("new.txt");
        loader.Rescan();
        Assert.True(text.isMissing);
        Assert.True(loader.TryGetInfo(persistentID, out AssetInfo? tombstone));
        Assert.Equal(AssetImportStatus.Missing, tombstone!.status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleSourceReimportsAndUpdatesCanonicalInstanceInPlace(bool preserveTimestamp)
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Text/reload.txt", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        TextAsset before = Assert.IsType<TextAsset>(loader.Load(new AssetPath(new AssetSourceID(), "Text/reload.txt"), typeof(TextAsset)));
        Guid persistentID = before.identity.persistentID;
        long version = before.contentVersion;
        string sourcePath = workspace.SourcePath("Text/reload.txt");
        DateTime sourceTime = File.GetLastWriteTimeUtc(sourcePath);

        workspace.WriteText("Text/reload.txt", "two");
        if (preserveTimestamp)
        {
            File.SetLastWriteTimeUtc(sourcePath, sourceTime);
        }
        TextAsset after = Assert.IsType<TextAsset>(loader.Load(new AssetPath(new AssetSourceID(), "Text/reload.txt"), typeof(TextAsset)));

        Assert.Same(before, after);
        Assert.Equal(persistentID, after.identity.persistentID);
        Assert.Equal("two", after.content);
        Assert.Equal(version + 1, after.contentVersion);
    }

    [Fact]
    public void ImportDependencyCycleIsRejectedWithClosedPathChain()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Import/a.importgraph", "Import/b.importgraph");
        workspace.WriteText("Import/b.importgraph", "Import/a.importgraph");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);

        Assert.True(loader.Import(new AssetPath(new AssetSourceID(), "Import/a.importgraph")));
        Assert.False(loader.Import(new AssetPath(new AssetSourceID(), "Import/b.importgraph")));
        Assert.True(loader.TryGetInfo(new AssetPath(new AssetSourceID(), "Import/b.importgraph"), out AssetInfo? info));
        Assert.NotNull(info);
        Assert.Equal(AssetImportStatus.Failed, info.status);
        string diagnostic = Assert.Single(info.diagnostics);

        Assert.Contains("Import/a.importgraph", diagnostic);
        Assert.Contains("Import/b.importgraph", diagnostic);
        Assert.Contains("->", diagnostic);
    }

    [Fact]
    public void SavePreservesIdentityIncrementsVersionAndRejectsDifferentPath()
    {
        using var workspace = new TestWorkspace();
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        var asset = new MutableAsset { value = "one" };

        Assert.True(loader.Save(new AssetPath(new AssetSourceID(), "Data/value.mutableasset"), asset));
        Guid persistentID = asset.identity.persistentID;
        long version = asset.contentVersion;
        asset.value = "two";
        Assert.True(loader.Save(asset));

        Assert.Equal(persistentID, asset.identity.persistentID);
        Assert.Equal(version + 1, asset.contentVersion);
        Assert.Equal("two", workspace.ReadText("Data/value.mutableasset"));
        Assert.Same(asset, loader.Load(persistentID, typeof(MutableAsset)));
        Assert.Throws<InvalidOperationException>(() => loader.Save(new AssetPath(new AssetSourceID(), "Data/copy.mutableasset"), asset));
    }

    [Fact]
    public void FailedReimportKeepsPreviousCanonicalStateAndVersion()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Data/stable.mutableasset", "one");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        MutableAsset asset = Assert.IsType<MutableAsset>(
            loader.Load(new AssetPath(new AssetSourceID(), "Data/stable.mutableasset"), typeof(MutableAsset))
        );
        long version = asset.contentVersion;

        workspace.WriteText("Data/stable.mutableasset", "!invalid!");
        Assert.False(loader.Import(new AssetPath(new AssetSourceID(), "Data/stable.mutableasset")));
        Assert.True(loader.TryGetInfo(new AssetPath(new AssetSourceID(), "Data/stable.mutableasset"), out AssetInfo? info));
        Assert.NotNull(info);
        Assert.Equal(AssetImportStatus.Failed, info.status);
        Assert.Contains(info.diagnostics, static value => value.Contains("InvalidDataException"));

        Assert.Equal("one", asset.value);
        Assert.Equal(version, asset.contentVersion);
    }

    [Fact]
    public void FailedReimportPublishesCurrentDiagnosticUntilSuccessfulRetry()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Data/diagnostic.mutableasset", "valid");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        var sink = new TestDiagnosticSink();
        m_diagnostics.RegisterSink(sink);
        try
        {
            MutableAsset asset = Assert.IsType<MutableAsset>(
                loader.Load(new AssetPath(new AssetSourceID(), "Data/diagnostic.mutableasset"), typeof(MutableAsset))
            );
            workspace.WriteText("Data/diagnostic.mutableasset", "!invalid!");

            Assert.False(loader.Import(new AssetPath(new AssetSourceID(), "Data/diagnostic.mutableasset")));
            DiagnosticReport report = Assert.Single(
                sink.reports.Values.Where(value => (value.source.displayName == "Data/diagnostic.mutableasset"))
            );
            Diagnostic diagnostic = Assert.Single(report.diagnostics);
            Assert.Equal("ASSET-IMPORT", diagnostic.code);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.severity);

            workspace.WriteText("Data/diagnostic.mutableasset", "recovered");
            Assert.True(loader.Import(new AssetPath(new AssetSourceID(), "Data/diagnostic.mutableasset")));
            Assert.DoesNotContain(
                sink.reports.Values,
                value => value.source.displayName == "Data/diagnostic.mutableasset"
            );
            Assert.Equal("recovered", asset.value);
        }
        finally
        {
            m_diagnostics.UnregisterSink(sink);
        }
    }

    [Fact]
    public void UnchangedFailedSourceIsNotRetriedUntilItsInputChanges()
    {
        using var workspace = new TestWorkspace();
        workspace.WriteText("Data/retry.mutableasset", "!invalid!");
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        var path = new AssetPath(new AssetSourceID(), "Data/retry.mutableasset");
        Assert.False(loader.Import(path));
        int failedAttempts = MutableAssetImporter.attempts;
        for (int index = 0; index < 5; index++)
        {
            loader.Rescan();
        }
        Assert.Equal(failedAttempts, MutableAssetImporter.attempts);

        workspace.WriteText("Data/retry.mutableasset", "repaired");
        loader.Rescan();
        Assert.Equal(failedAttempts + 1, MutableAssetImporter.attempts);
        Assert.Equal("repaired", Assert.IsType<MutableAsset>(loader.Load(path, typeof(MutableAsset))).value);
    }

    [Fact]
    public void FailedSavePreservesCommittedSourceMetaArtifactAndVersion()
    {
        using var workspace = new TestWorkspace();
        using AssetLoader loader = workspace.CreateLoader(m_types, m_serialization, m_identities, m_diagnostics, m_logs);
        var asset = new MutableAsset { value = "one" };
        Assert.True(loader.Save(new AssetPath(new AssetSourceID(), "Data/rollback.mutableasset"), asset));
        byte[] sourceBefore = File.ReadAllBytes(workspace.SourcePath("Data/rollback.mutableasset"));
        byte[] metaBefore = File.ReadAllBytes(workspace.SourcePath("Data/rollback.mutableasset.imeta"));
        Assert.True(loader.TryGetArtifact(asset.identity.persistentID, "runtime", out AssetArtifactInfo? artifact));
        Assert.NotNull(artifact);
        byte[] artifactBefore;
        using (ArtifactLease before = loader.AcquireArtifact(asset.identity.persistentID, "runtime"))
        {
            artifactBefore = before.ReadAllBytes();
        }
        long versionBefore = asset.contentVersion;
        asset.value = "!invalid!";

        Assert.Throws<InvalidDataException>(() => loader.Save(asset));

        Assert.Equal(sourceBefore, File.ReadAllBytes(workspace.SourcePath("Data/rollback.mutableasset")));
        Assert.Equal(metaBefore, File.ReadAllBytes(workspace.SourcePath("Data/rollback.mutableasset.imeta")));
        using (ArtifactLease after = loader.AcquireArtifact(asset.identity.persistentID, "runtime"))
        {
            Assert.Equal(artifactBefore, after.ReadAllBytes());
        }
        Assert.Equal(versionBefore, asset.contentVersion);
    }
}
