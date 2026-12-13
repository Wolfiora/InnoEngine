using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Runtime.Tests;

public sealed class SessionSnapshotTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoSessionSnapshots", Guid.NewGuid().ToString("N"));
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_scope;
    private readonly EngineHost m_host;
    private readonly AssetPipeline m_assets;

    public SessionSnapshotTests()
    {
        m_scope = m_identities.EnterScope();
        m_host = new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(SessionSnapshotTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();
        string assets = Path.Combine(m_root, "Assets");
        Directory.CreateDirectory(assets);
        Directory.CreateDirectory(Path.Combine(m_root, "Library"));
        File.WriteAllText(Path.Combine(assets, "item.txt"), "Inventory definition");
        m_assets = new AssetPipeline(
            m_host.modules,
            m_host.types,
            m_host.serialization,
            m_identities,
            m_host.diagnostics,
            m_host.logs,
            new AssetPipelineOptions(assets, Path.Combine(m_root, "Library")) with { enableFileSystemWatcher = false }
        );
        m_assets.Rescan();
    }

    [Fact]
    public void NestedStateAndCanonicalAssetsRoundTripWithoutApplyingToTheLiveWorld()
    {
        using RuntimeSession session = CreateSession();
        using IDisposable play = m_host.generations.AcquireRead("active Play Mode session");
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = SceneManager.LoadNewScene("Unchanged");
        TextAsset definition = m_assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "item.txt"));
        var original = new Progress
        {
            inventory = [new Item { count = 3, definition = definition }],
            quests = new Dictionary<string, int> { ["Explore"] = 7 },
            marker = [1, 2, 3]
        };
        byte[] bytes = SessionSnapshots.Serialize(original);
        original.quests["Explore"] = 9;
        Progress candidate = SessionSnapshots.Deserialize<Progress>(bytes);
        Assert.NotSame(original, candidate);
        Assert.Equal(7, candidate.quests["Explore"]);
        Assert.Equal(3, Assert.Single(candidate.inventory).count);
        Assert.Same(definition, candidate.inventory[0].definition);
        Array.Clear(bytes);
        Assert.Equal(new byte[] { 1, 2, 3 }, candidate.marker);
        Assert.Same(scene, Assert.Single(SceneManager.loadedScenes));
        Assert.Empty(scene.GetObjects());
    }

    [Fact]
    public void CorruptionCancellationAndMissingReferencesLeaveCurrentStateUntouched()
    {
        using RuntimeSession session = CreateSession();
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = SceneManager.LoadNewScene("Still running");
        var current = new Progress { quests = new Dictionary<string, int> { ["Active"] = 11 } };
        byte[] valid = SessionSnapshots.Serialize(current);
        Assert.Throws<InvalidDataException>(() => SessionSnapshots.Deserialize<Progress>(valid.AsSpan(0, valid.Length / 2)));
        Assert.Throws<InvalidDataException>(() => SessionSnapshots.Deserialize<Progress>([0, 1, 2]));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => SessionSnapshots.Serialize(current, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => SessionSnapshots.Deserialize<Progress>(valid, cancellation.Token));
        TextAsset definition = m_assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "item.txt"));
        byte[] withAsset = SessionSnapshots.Serialize(new Progress { inventory = [new Item { definition = definition }] });
        File.Delete(Path.Combine(m_root, "Assets", "item.txt"));
        m_assets.Rescan();
        Assert.Throws<InvalidDataException>(() => SessionSnapshots.Deserialize<Progress>(withAsset));
        Assert.Equal(11, current.quests["Active"]);
        Assert.Same(scene, Assert.Single(SceneManager.loadedScenes));
        Assert.Empty(scene.GetObjects());
    }

    [Fact]
    public void SnapshotAdmissionRejectsLiveObjectsForeignThreadsAndExpiredSessions()
    {
        using RuntimeSession session = CreateSession();
        using (session.EnterExecutionScope())
        {
            GameScene scene = SceneManager.LoadNewScene("Live");
            GameObject owner = scene.CreateObject("Owner");
            Assert.Throws<InvalidOperationException>(() => SessionSnapshots.Serialize(scene));
            Assert.Throws<InvalidOperationException>(() => SessionSnapshots.Serialize(new LiveState { target = owner }));
            Assert.Throws<InvalidOperationException>(() => SessionSnapshots.Deserialize<GameScene>([0]));
            Exception? failure = null;
            var thread = new Thread(() => failure = Record.Exception(() => SessionSnapshots.Serialize(new Progress())));
            thread.Start();
            thread.Join();
            Assert.IsType<InvalidOperationException>(failure);
            Assert.Same(owner, Assert.Single(scene.GetObjects()));
        }
        Assert.Throws<InvalidOperationException>(() => SessionSnapshots.Serialize(new Progress()));
        using (session.EnterExecutionScope())
        {
            session.Dispose();
            Assert.Throws<ObjectDisposedException>(() => SessionSnapshots.Serialize(new Progress()));
        }
    }

    [Fact]
    public void CancellationDuringCaptureReleasesTheGenerationBeforeTheNextOperation()
    {
        using RuntimeSession session = CreateSession();
        using IDisposable scope = session.EnterExecutionScope();
        using var cancellation = new CancellationTokenSource();
        var value = new CancelingState { cancellation = cancellation };
        Assert.Throws<OperationCanceledException>(() => SessionSnapshots.Serialize(value, cancellation.Token));
        value.cancellation = null;
        byte[] bytes = SessionSnapshots.Serialize(value);
        Assert.Equal(3, SessionSnapshots.Deserialize<CancelingState>(bytes).value);
    }

    [Fact]
    public void SessionsResolveTheirOwnCapabilitiesAndReturnIndependentCandidates()
    {
        using RuntimeSession first = CreateSession();
        using RuntimeSession second = CreateSession();
        using RuntimeSession unavailable = m_host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread
        });
        byte[] bytes;
        using (first.EnterExecutionScope())
        {
            bytes = SessionSnapshots.Serialize(new Progress { marker = [4, 5] });
        }
        using (unavailable.EnterExecutionScope())
        {
            Assert.Throws<NotSupportedException>(() => SessionSnapshots.Deserialize<Progress>(bytes));
        }
        Progress other;
        using (second.EnterExecutionScope())
        {
            other = SessionSnapshots.Deserialize<Progress>(bytes);
            other.marker[0] = 99;
        }
        using (first.EnterExecutionScope())
        {
            Assert.Equal(new byte[] { 4, 5 }, SessionSnapshots.Deserialize<Progress>(bytes).marker);
        }
    }

    public void Dispose()
    {
        m_assets.Dispose();
        m_host.Dispose();
        m_scope.Dispose();
        Directory.Delete(m_root, recursive: true);
    }

    private RuntimeSession CreateSession()
        => m_host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            referenceResolvers = [m_assets]
        });

    public sealed class Progress : ISerializable
    {
        [SerializableProperty]
        public Item[] inventory { get; set; } = [];

        [SerializableProperty]
        public Dictionary<string, int> quests { get; set; } = [];

        [SerializableProperty]
        public byte[] marker { get; set; } = [];
    }

    public struct Item
    {
        [SerializableProperty]
        public int count { get; set; }

        [SerializableProperty]
        public TextAsset? definition { get; set; }
    }

    public sealed class LiveState : ISerializable
    {
        [SerializableProperty]
        public GameObject? target { get; set; }
    }

    public sealed class CancelingState : ISerializable
    {
        public CancellationTokenSource? cancellation { get; set; }

        [SerializableProperty]
        public int value
        {
            get
            {
                cancellation?.Cancel();
                return 3;
            }
            set {}
        }
    }
}
