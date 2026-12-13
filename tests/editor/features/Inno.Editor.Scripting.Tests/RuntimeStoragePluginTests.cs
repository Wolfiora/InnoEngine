using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;
using Inno.Core.Serialization;
using Inno.Plugins;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class RuntimeStoragePluginTests : ScriptingPipelineFixture
{
    [Fact]
    public void FileBackedSavesSurvivePluginReplacementAndRejectBadDataInIndependentSessions()
    {
        int revision = 1;
        Guid sourceID = Guid.NewGuid();
        void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "stored-snapshots.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.stored-snapshots", displayName = "Stored snapshots" },
            new Dictionary<string, byte[]>
            {
                ["Assets/StoredSnapshotSystem.cs"] = Encoding.UTF8.GetBytes(Source(revision)),
                ["Assets/StoredSnapshotSystem.cs.imeta"] = CreateScriptSourceMeta(serialization, sourceID)
            }
        );
        using var fixture = new ScriptingFixture(Install);
        fixture.Write("definition.txt", "Inventory definition");
        fixture.Write("optional.txt", "Optional definition");
        ScriptCompilationResult deployment = fixture.CompileRuntimeDeployment();
        Assert.True(deployment.success, FormatDiagnostics(deployment));
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        string first = Path.Combine(fixture.projectRoot, "PlayerData", "first");
        string second = Path.Combine(fixture.projectRoot, "PlayerData", "second");

        using var worker = new PluginExecutionFixture(fixture);
        string[] saved = worker.RunSnapshots(compiled, "storage", "save:7", "save:2");
        Assert.Equal(new[] { "saved", "saved" }, saved);
        File.Delete(Path.Combine(fixture.projectRoot, "Assets", "optional.txt"));
        fixture.Rescan();

        revision = 2;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult updated = fixture.CompilePendingPluginReload(reload);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);

        string[] restored = worker.RunSnapshots(updated, "storage", "load", "load");
        Assert.Equal(
            new[] { "7:3:Inventory definition:rejected:rejected:2", "2:3:Inventory definition:rejected:rejected:2" },
            restored
        );
        foreach (string root in new[] { first, second })
        {
            Assert.Equal(
                new[] { "missing.bin", "slot.bin", "truncated.bin" },
                Directory.GetFiles(Path.Combine(root, "saves")).Select(Path.GetFileName).Order(StringComparer.Ordinal)
            );
        }
    }

    private static string Source(int revision) => $$"""
        using System;
        using System.Collections.Generic;
        using System.IO;
        using System.Threading;
        using InnoEngine.Assets;
        using InnoEngine.Core;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;
        using InnoEngine.Serialization;
        using InnoEngine.Storage;

        public sealed class StoredProgress : ISerializable
        {
            [SerializableProperty]
            public StoredItem[] inventory { get; set; } = [];
            [SerializableProperty]
            public Dictionary<string, int> quests { get; set; } = [];
        }

        public struct StoredItem
        {
            [SerializableProperty]
            public int count { get; set; }
            [SerializableProperty]
            public TextAsset? definition { get; set; }
        }

        [StableTypeID("5c3f3e64-0f0d-4b8f-9d0e-2f4f4b2e8a61")]
        public sealed class StoredSnapshotSystem : GameSystem
        {
            private static readonly StorageKey SLOT = new("saves/slot.bin");
            private static readonly StorageKey TRUNCATED = new("saves/truncated.bin");
            private static readonly StorageKey MISSING = new("saves/missing.bin");

            protected override void Start()
            {
                TextAsset definition = Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "definition.txt"));
                string[] command = scene.name.Split(':');
                if (command[0] == "save")
                {
                    Save(definition, int.Parse(command[1]));
                    scene.name = "saved";
                    return;
                }
                StoredProgress current = SessionSnapshots.Deserialize<StoredProgress>(Read(SLOT));
                StoredItem item = current.inventory[0];
                if (!ReferenceEquals(definition, item.definition))
                {
                    throw new InvalidOperationException("Stored snapshot did not resolve the canonical asset.");
                }
                scene.name = current.quests["Explore"] + ":" + item.count + ":" + definition.content + ":" + Reject(TRUNCATED) + ":" + Reject(MISSING) + ":{{revision}}";
            }

            private static void Save(
                TextAsset definition,
                int explore
            ) {
                byte[] saved = SessionSnapshots.Serialize(new StoredProgress
                {
                    inventory = [new StoredItem { count = 3, definition = definition }],
                    quests = new Dictionary<string, int> { ["Explore"] = explore }
                });
                Storage.WriteAsync(SLOT, saved).AsTask().GetAwaiter().GetResult();
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                byte[] replacement = SessionSnapshots.Serialize(new StoredProgress { quests = new Dictionary<string, int> { ["Explore"] = -1 } });
                try
                {
                    Storage.WriteAsync(SLOT, replacement, cancellation.Token).AsTask().GetAwaiter().GetResult();
                    throw new InvalidOperationException("A canceled save replaced the previous value.");
                }
                catch (OperationCanceledException)
                {
                }
                Storage.WriteAsync(TRUNCATED, saved.AsMemory(0, saved.Length / 2)).AsTask().GetAwaiter().GetResult();
                TextAsset optional = Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "optional.txt"));
                byte[] referencing = SessionSnapshots.Serialize(new StoredProgress { inventory = [new StoredItem { definition = optional }] });
                Storage.WriteAsync(MISSING, referencing).AsTask().GetAwaiter().GetResult();
            }

            private static byte[] Read(StorageKey key)
                => Storage.ReadAsync(key).AsTask().GetAwaiter().GetResult() ?? throw new InvalidOperationException($"'{key}' was not stored.");

            private static string Reject(StorageKey key)
            {
                try
                {
                    _ = SessionSnapshots.Deserialize<StoredProgress>(Read(key));
                    return "accepted";
                }
                catch (InvalidDataException)
                {
                    return "rejected";
                }
            }
        }
        """;
}
