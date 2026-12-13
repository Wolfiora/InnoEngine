using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.Storage.FileSystem;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Storage;
using Inno.Storage.Runtime;

using ApplicationStorage = Inno.Storage.Storage;

namespace Inno.Runtime.Tests;

public sealed class SessionSnapshotStorageTests : IDisposable
{
    private readonly StorageExecutionContext m_storageExecutionContext = new();

    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoSnapshotStorage", Guid.NewGuid().ToString("N"));
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_scope;
    private readonly EngineHost m_host;
    private readonly AssetPipeline m_assets;

    public SessionSnapshotStorageTests()
    {
        m_scope = m_identities.EnterScope();
        m_host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(SessionSnapshotStorageTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        string assets = Path.Combine(m_root, "Assets");
        Directory.CreateDirectory(assets);
        Directory.CreateDirectory(Path.Combine(m_root, "Library"));
        m_assets = new AssetPipeline(
            m_host.modules,
            m_host.types,
            m_host.serialization,
            m_identities,
            m_host.diagnostics,
            m_host.logs,
            AssetPipelineOptions.Create(assets, Path.Combine(m_root, "Library")) with { enableFileSystemWatcher = false }
        );
        m_assets.Rescan();
    }

    [Fact]
    public void InterruptedSaveAndInvalidLoadPreserveThePreviousFileAndCurrentState()
    {
        var key = new StorageKey("saves/slot-1.bin");
        using RuntimeSession session = CreateSession("first");
        using IDisposable storage = m_storageExecutionContext.EnterScope(session.subsystems.GetRequiredSubsystem<StorageRuntime>());
        var current = new SavedProgress
        {
            inventory = [new SavedItem { name = "Lamp", count = 2 }],
            quests = new Dictionary<string, int> { ["Explore"] = 3 }
        };
        byte[] saved = Capture(session, current);
        ApplicationStorage.WriteAsync(key, saved).AsTask().GetAwaiter().GetResult();
        current.quests["Explore"] = 4;
        byte[] replacement = Capture(session, current);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => ApplicationStorage.WriteAsync(key, replacement, cancellation.Token).AsTask().GetAwaiter().GetResult()
        );
        Assert.Equal(saved, ApplicationStorage.ReadAsync(key).AsTask().GetAwaiter().GetResult());
        Assert.Equal<string?[]>(
            ["slot-1.bin"],
            Array.ConvertAll(Directory.GetFiles(Path.Combine(m_root, "first", "saves")), Path.GetFileName)
        );

        var truncated = new StorageKey("saves/truncated.bin");
        ApplicationStorage.WriteAsync(truncated, replacement.AsMemory(0, replacement.Length / 2)).AsTask().GetAwaiter().GetResult();
        byte[] invalid = ApplicationStorage.ReadAsync(truncated).AsTask().GetAwaiter().GetResult()!;
        byte[] previous = ApplicationStorage.ReadAsync(key).AsTask().GetAwaiter().GetResult()!;
        using (session.EnterExecutionScope())
        {
            Assert.Throws<InvalidDataException>(() => SessionSnapshots.Deserialize<SavedProgress>(invalid));
            SavedProgress restored = SessionSnapshots.Deserialize<SavedProgress>(previous);
            Assert.Equal(3, restored.quests["Explore"]);
            Assert.Equal("Lamp", Assert.Single(restored.inventory).name);
        }
        Assert.Equal(4, current.quests["Explore"]);
    }

    [Fact]
    public void IndependentSessionsAndStorageScopesDecodeTheirOwnCandidates()
    {
        var key = new StorageKey("saves/slot.bin");
        using RuntimeSession first = CreateSession("first");
        using RuntimeSession second = CreateSession("second");
        StorageRuntime firstStorage = first.subsystems.GetRequiredSubsystem<StorageRuntime>();
        StorageRuntime secondStorage = second.subsystems.GetRequiredSubsystem<StorageRuntime>();
        firstStorage
            .WriteAsync(key, Capture(first, new SavedProgress { quests = new() { ["First"] = 1 } }))
            .AsTask()
            .GetAwaiter()
            .GetResult();
        secondStorage
            .WriteAsync(key, Capture(second, new SavedProgress { quests = new() { ["Second"] = 2 } }))
            .AsTask()
            .GetAwaiter()
            .GetResult();
        byte[] firstBytes = firstStorage.ReadAsync(key).AsTask().GetAwaiter().GetResult()!;
        byte[] secondBytes = secondStorage.ReadAsync(key).AsTask().GetAwaiter().GetResult()!;
        using (second.EnterExecutionScope())
        {
            SavedProgress copy = SessionSnapshots.Deserialize<SavedProgress>(firstBytes);
            copy.quests["First"] = 9;
            Assert.Equal(2, SessionSnapshots.Deserialize<SavedProgress>(secondBytes).quests["Second"]);
        }
        using (first.EnterExecutionScope())
        {
            Assert.Equal(1, SessionSnapshots.Deserialize<SavedProgress>(firstBytes).quests["First"]);
        }
    }

    public void Dispose()
    {
        m_assets.Dispose();
        m_host.Dispose();
        m_scope.Dispose();
        Directory.Delete(m_root, recursive: true);
    }

    private RuntimeSession CreateSession(string storage)
        => m_host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            referenceResolvers = [m_assets],
            createSubsystems = _ =>
            [
                RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(
                    new FileSystemApplicationStorage(Path.Combine(m_root, storage))
                ))
            ]
        });

    private static byte[] Capture(
        RuntimeSession session,
        SavedProgress progress
    ) {
        using (session.EnterExecutionScope())
        {
            return SessionSnapshots.Serialize(progress);
        }
    }

    public sealed class SavedProgress : ISerializable
    {
        [SerializableProperty]
        public SavedItem[] inventory { get; set; } = [];

        [SerializableProperty]
        public Dictionary<string, int> quests { get; set; } = [];
    }

    public struct SavedItem
    {
        [SerializableProperty]
        public string name { get; set; }

        [SerializableProperty]
        public int count { get; set; }
    }
}
