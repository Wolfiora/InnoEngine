using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;

namespace Inno.Assets.Pipeline.Tests;

public sealed class AssetFileSystemChangeTests
{
    [Fact]
    public void WatcherCoalescesCreateChangeAndDeleteThroughPublicCoordinator()
    {
        string root = CreateRoot();
        try
        {
            using var fileSystem = new AssetFileSystem(root, autoStart: true, flushDelayMs: 20);
            string path = Path.Combine(root, "Flow", "item.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "one");
            File.WriteAllText(path, "two");
            IReadOnlyList<AssetChangedEvent> observed = fileSystem.WaitForIdle();

            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "Flow/item.txt"), out AssetFileEntry created));
            Assert.False(created.isDirectory);

            File.Delete(path);
            observed = observed.Concat(fileSystem.WaitForIdle()).ToArray();

            Assert.False(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "Flow/item.txt"), out _));
            Assert.Contains(observed, static change => (
                change.relativePath == "Flow/item.txt"
                && change.changeType.HasFlag(WatcherChangeTypes.Deleted)
            ));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WatcherRenamePreservesOldAndNewRelativePaths()
    {
        string root = CreateRoot();
        try
        {
            string oldPath = Path.Combine(root, "old.txt");
            string newPath = Path.Combine(root, "new.txt");
            File.WriteAllText(oldPath, "value");
            using var fileSystem = new AssetFileSystem(root, autoStart: true, flushDelayMs: 20);
            File.Move(oldPath, newPath);
            IReadOnlyList<AssetChangedEvent> observed = fileSystem.WaitForIdle();

            AssetChangedEvent renamed = Assert.Single(
                observed.Where(static change => change.changeType.HasFlag(WatcherChangeTypes.Renamed))
            );
            Assert.Equal("old.txt", renamed.oldRelativePath);
            Assert.Equal("new.txt", renamed.relativePath);
            Assert.False(fileSystem.Exists(new AssetPath(new AssetSourceID(), "old.txt")));
            Assert.True(fileSystem.Exists(new AssetPath(new AssetSourceID(), "new.txt")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WatcherKeepsReplacementAtTheOriginalSourcePath()
    {
        string root = CreateRoot();
        try
        {
            const string SOURCE = "shader.ishader";
            string path = Path.Combine(root, SOURCE);
            string candidate = path + ".staging-" + Guid.NewGuid().ToString("N");
            string backup = path + ".staging-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(path, "original");
            File.WriteAllText(candidate, "replacement");
            using var fileSystem = new AssetFileSystem(root, autoStart: true, flushDelayMs: 20);

            File.Move(path, backup);
            File.Move(candidate, path);

            IReadOnlyList<AssetChangedEvent> observed = fileSystem.WaitForIdle();
            Assert.Contains(observed, static change => change.relativePath == SOURCE);
            Assert.All(observed, static change =>
            {
                Assert.Equal(SOURCE, change.relativePath);
                Assert.Empty(change.oldRelativePath);
                Assert.False(change.changeType.HasFlag(WatcherChangeTypes.Deleted));
                Assert.False(change.changeType.HasFlag(WatcherChangeTypes.Renamed));
            });
            Assert.True(fileSystem.Exists(new AssetPath(new AssetSourceID(), SOURCE)));
            Assert.False(fileSystem.Exists(new AssetPath(new AssetSourceID(), Path.GetFileName(backup))));
            Assert.Equal("replacement", File.ReadAllText(path));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WatcherPublishesSettingsSidecarChangesWithoutExposingMetadataAsAssets()
    {
        string root = CreateRoot();
        try
        {
            using var fileSystem = new AssetFileSystem(root, autoStart: true, flushDelayMs: 20);
            File.WriteAllText(Path.Combine(root, "asset.txt.imeta"), "cache");
            File.WriteAllText(Path.Combine(root, "asset.txt.abin"), "generated");
            Thread.Sleep(100);
            IReadOnlyList<AssetChangedEvent> changes = fileSystem.WaitForIdle();

            Assert.Contains(changes, static change => change.relativePath == "asset.txt.imeta");
            Assert.DoesNotContain(changes, static change => change.relativePath.EndsWith(".abin", StringComparison.Ordinal));
            Assert.False(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "asset.txt.imeta"), out _));
            Assert.False(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "asset.txt.abin"), out _));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoAssetsFileChangeTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
