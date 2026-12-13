using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;

namespace Inno.Assets.Pipeline.Tests;

public sealed class AssetFileSystemTests
{
    [Fact]
    public void RefreshPreservesUnchangedEntryInstancesAndRuntimeIdentities()
    {
        string root = CreateRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Folder"));
            File.WriteAllText(Path.Combine(root, "Folder", "value.txt"), "value");
            using var fileSystem = new AssetFileSystem(root, autoStart: false);
            AssetFileEntry[] previous = fileSystem.GetEntries().ToArray();
            RuntimeIdentity?[] identities = previous.Select(static entry => entry.identity.runtimeIdentity).ToArray();
            fileSystem.Refresh();
            for (int index = 0; index < previous.Length; index++)
            {
                Assert.True(fileSystem.TryGetEntry(previous[index].assetPath, out AssetFileEntry current));
                Assert.Same(previous[index], current);
                Assert.Equal(identities[index], current.identity.runtimeIdentity);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void FailedEnumerationKeepsThePreviousCompleteIndexAndItsIdentities()
    {
        string root = CreateRoot();
        string moved = root + ".temporarily-moved";
        try
        {
            File.WriteAllText(Path.Combine(root, "value.txt"), "value");
            using var fileSystem = new AssetFileSystem(root, autoStart: false);
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "value.txt"), out AssetFileEntry previous));
            RuntimeIdentity? identity = previous.identity.runtimeIdentity;
            Directory.Move(root, moved);
            try
            {
                Assert.Throws<DirectoryNotFoundException>(() => fileSystem.Refresh());
                Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "value.txt"), out AssetFileEntry retained));
                Assert.Same(previous, retained);
                Assert.Equal(identity, retained.identity.runtimeIdentity);
            }
            finally
            {
                Directory.Move(moved, root);
            }
            fileSystem.Refresh();
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "value.txt"), out AssetFileEntry restored));
            Assert.Same(previous, restored);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void RefreshRetiresRemovedEntriesAndPreservesUnaffectedEntries()
    {
        string root = CreateRoot();
        try
        {
            File.WriteAllText(Path.Combine(root, "keep.txt"), "keep");
            File.WriteAllText(Path.Combine(root, "remove.txt"), "remove");
            using var fileSystem = new AssetFileSystem(root, autoStart: false);
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "keep.txt"), out AssetFileEntry keep));
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "remove.txt"), out AssetFileEntry removed));
            File.Delete(Path.Combine(root, "remove.txt"));
            File.WriteAllText(Path.Combine(root, "added.txt"), "added");
            fileSystem.Refresh();
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "keep.txt"), out AssetFileEntry retained));
            Assert.Same(keep, retained);
            Assert.False(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "remove.txt"), out _));
            Assert.Null(removed.identity.runtimeIdentity);
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "added.txt"), out AssetFileEntry added));
            Assert.NotNull(added.identity.runtimeIdentity);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void QueriesRejectRootedAndTraversalPaths()
    {
        string root = CreateRoot();
        try
        {
            using var fileSystem = new AssetFileSystem(root, autoStart: false);

            Assert.Throws<ArgumentException>(() => new AssetPath(new AssetSourceID(), "../outside.txt"));
            Assert.Throws<ArgumentException>(() => new AssetPath(new AssetSourceID(), "A/../../outside"));
            Assert.Throws<ArgumentException>(() => new AssetPath(new AssetSourceID(), Path.GetFullPath(root)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void RefreshIndexesDirectoriesAndFiles()
    {
        string root = CreateRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Config"));
            File.WriteAllText(Path.Combine(root, "Config", "a.json"), "{}");
            File.WriteAllText(Path.Combine(root, "readme.txt"), "hi");

            using var fs = new AssetFileSystem(root, autoStart: false);
            IReadOnlyList<AssetFileEntry> entries = fs.GetEntries(includeDirectories: true);

            Assert.Contains(entries, static x => x.assetPath == new AssetPath(new AssetSourceID(), string.Empty) && x.isDirectory);
            Assert.Contains(entries, static x => x.assetPath == new AssetPath(new AssetSourceID(), "Config") && x.isDirectory);
            Assert.Contains(entries, static x => x.assetPath == new AssetPath(new AssetSourceID(), "Config/a.json") && !x.isDirectory);
            Assert.Contains(entries, static x => x.assetPath == new AssetPath(new AssetSourceID(), "readme.txt") && !x.isDirectory);

            IReadOnlyList<AssetFileEntry> rootChildren = fs.GetChildren(new AssetPath(new AssetSourceID(), string.Empty));
            Assert.Equal(2, rootChildren.Count);
            Assert.Equal(new AssetPath(new AssetSourceID(), "Config"), rootChildren[0].assetPath);
            Assert.Equal(new AssetPath(new AssetSourceID(), "readme.txt"), rootChildren[1].assetPath);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void WatcherPublishesChangesOnlyWhenOwnerPolls()
    {
        string root = CreateRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Config"));
            string file = Path.Combine(root, "Config", "watch.txt");
            File.WriteAllText(file, "a");

            using var fs = new AssetFileSystem(root, autoStart: true, flushDelayMs: 20);
            File.WriteAllText(file, "b");
            IReadOnlyList<AssetChangedEvent> batch = fs.WaitForIdle();

            Assert.Contains(batch, static x => x.relativePath == "Config/watch.txt");
            Assert.True(fs.Exists(new AssetPath(new AssetSourceID(), "Config/watch.txt")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void EntriesExposeLastExtensionDisplayNameAndFilterDatabaseNoise()
    {
        string root = CreateRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Scripts"));
            File.WriteAllText(Path.Combine(root, "Scripts", "Tool.editor.cs"), "class Tool {} ");
            File.WriteAllText(Path.Combine(root, "Scripts", "Tool.editor.cs.imeta"), "meta");
            File.WriteAllText(Path.Combine(root, "Scripts", "Tool.pdb"), "symbols");
            File.WriteAllText(Path.Combine(root, ".DS_Store"), "noise");

            using var fileSystem = new AssetFileSystem(root, autoStart: false);
            AssetFileEntry entry = Assert.Single(fileSystem.GetEntries(includeDirectories: false));

            Assert.Equal("Tool.editor.cs", entry.name);
            Assert.Equal("Tool.editor", entry.nameWithoutExtension);
            Assert.Equal(".cs", entry.extension);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void RefreshTreatsProjectTildeDirectoriesAsOrdinaryWritableContent()
    {
        string root = CreateRoot();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "~Starter", "Scenes"));
            File.WriteAllText(Path.Combine(root, "~Starter", "Scenes", "Game.cs"), "public sealed class Game { }");
            File.WriteAllText(Path.Combine(root, "~Standalone.cs"), "sample-like file");

            using var fileSystem = new AssetFileSystem(root, autoStart: false);

            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "~Starter"), out AssetFileEntry tildeRoot));
            Assert.False(tildeRoot.isSample);
            Assert.False(tildeRoot.isSampleContent);
            Assert.True(
                fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "~Starter/Scenes/Game.cs"), out AssetFileEntry tildeContent)
            );
            Assert.False(tildeContent.isSample);
            Assert.False(tildeContent.isSampleContent);
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "~Standalone.cs"), out AssetFileEntry ordinaryFile));
            Assert.False(ordinaryFile.isSample);
            Assert.False(ordinaryFile.isSampleContent);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void MultipleSourcesKeepCanonicalPathsNamesAndReadOnlyStateIsolated()
    {
        string root = CreateRoot();
        string project = Path.Combine(root, "Assets");
        string plugin = Path.Combine(root, "PluginAssets");
        try
        {
            Directory.CreateDirectory(project);
            Directory.CreateDirectory(plugin);
            File.WriteAllText(Path.Combine(project, "same.txt"), "project");
            File.WriteAllText(Path.Combine(plugin, "same.txt"), "plugin");
            var pluginID = new AssetSourceID("tests.mount");
            using var fileSystem = new AssetFileSystem(
                [
                    new AssetSourceMount(new AssetSourceID(), project, isReadOnly: false),
                    new AssetSourceMount(pluginID, plugin, isReadOnly: true)
                ],
                autoStart: false
            );

            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), "same.txt"), out AssetFileEntry projectEntry));
            Assert.True(fileSystem.TryGetEntry(new AssetPath(pluginID, "same.txt"), out AssetFileEntry pluginEntry));
            Assert.True(fileSystem.TryGetEntry(new AssetPath(new AssetSourceID(), string.Empty), out AssetFileEntry projectRoot));
            Assert.True(fileSystem.TryGetEntry(new AssetPath(pluginID, string.Empty), out AssetFileEntry pluginRoot));
            Assert.Equal("same.txt", projectEntry.name);
            Assert.Equal("same.txt", pluginEntry.name);
            Assert.Equal("Assets", projectRoot.name);
            Assert.Equal("tests.mount", pluginRoot.name);
            Assert.False(projectEntry.isReadOnly);
            Assert.True(pluginEntry.isReadOnly);
            Assert.Equal(new AssetSourceID(), projectEntry.source);
            Assert.Equal(pluginID, pluginEntry.source);
            Assert.Contains(
                fileSystem.GetChildren(new AssetPath(new AssetSourceID(), string.Empty)),
                entry => entry.source == new AssetSourceID()
            );
            Assert.Contains(
                fileSystem.GetChildren(new AssetPath(new AssetSourceID(), string.Empty)),
                entry => entry.assetPath == new AssetPath(pluginID, string.Empty)
            );
            Assert.Contains(
                fileSystem.GetChildren(new AssetPath(pluginID, string.Empty)),
                entry => entry.assetPath == new AssetPath(pluginID, "same.txt")
            );
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static string CreateRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoAssetsIOTests", Guid.NewGuid().ToString("N"));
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
