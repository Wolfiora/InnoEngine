using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class RuntimeSnapshotPluginTests : ScriptingPipelineFixture
{
    [Fact]
    public void InstalledRuntimePluginRestoresNeutralBytesAfterItsPreviousGenerationIsCollected()
    {
        int revision = 1;
        Guid sourceID = Guid.NewGuid();
        void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "snapshots.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.snapshots", displayName = "Session snapshots" },
            new Dictionary<string, byte[]>
            {
                ["Assets/SnapshotSystem.cs"] = Encoding.UTF8.GetBytes(Source(revision)),
                ["Assets/SnapshotSystem.cs.imeta"] = CreateScriptSourceMeta(serialization, sourceID)
            }
        );
        using var fixture = new ScriptingFixture(Install);
        fixture.Write("definition.txt", "Inventory definition");
        ScriptCompilationResult deployment = fixture.CompileRuntimeDeployment();
        Assert.True(deployment.success, FormatDiagnostics(deployment));
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        (string bytes, WeakReference oldType) = RunSystem(fixture, "capture");
        Assert.NotEqual("capture", bytes);
        revision = 2;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult updated = fixture.CompilePendingPluginReload(reload);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.False(oldType.IsAlive);
        (string restored, _) = RunSystem(fixture, bytes);
        Assert.Equal("7:3:Inventory definition:2", restored);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (string result, WeakReference type) RunSystem(
        ScriptingFixture fixture,
        string name
    ) {
        var assetExecutionContext = new AssetExecutionContext();
        using RuntimeSession session = fixture.host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            referenceResolvers = [fixture.assets]
        });
        using IDisposable scope = session.EnterExecutionScope();
        using IDisposable assets = assetExecutionContext.EnterScope(fixture.assets);
        GameScene scene = SceneManager.LoadNewScene(name);
        Type type = fixture.ResolveActiveType("SnapshotSystem");
        scene.AddSystem(type);
        session.Tick(0.01f);
        return (scene.name, new WeakReference(type));
    }

    private static string Source(int revision) => $$"""
        using System;
        using System.Collections.Generic;
        using InnoEngine.Assets;
        using InnoEngine.Core;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;
        using InnoEngine.Serialization;

        public sealed class Progress : ISerializable
        {
            [SerializableProperty]
            public Item[] inventory { get; set; } = [];
            [SerializableProperty]
            public Dictionary<string, int> quests { get; set; } = [];
        }

        public struct Item
        {
            [SerializableProperty]
            public int count { get; set; }
            [SerializableProperty]
            public TextAsset? definition { get; set; }
        }

        [StableTypeID("1afecfa8-f73f-4f72-9db9-99167a63ad71")]
        public sealed class SnapshotSystem : GameSystem
        {
            protected override void Start()
            {
                TextAsset definition = Assets.Load<TextAsset>(new AssetPath(new AssetSourceID(), "definition.txt"));
                if (scene.name == "capture")
                {
                    var progress = new Progress
                    {
                        inventory = [new Item { count = 3, definition = definition }],
                        quests = new Dictionary<string, int> { ["Explore"] = 7 }
                    };
                    scene.name = Convert.ToBase64String(SessionSnapshots.Serialize(progress));
                    return;
                }
                Progress candidate = SessionSnapshots.Deserialize<Progress>(Convert.FromBase64String(scene.name));
                if (!ReferenceEquals(definition, candidate.inventory[0].definition))
                {
                    throw new InvalidOperationException("Snapshot did not resolve the canonical asset.");
                }
                scene.name = candidate.quests["Explore"] + ":" + candidate.inventory[0].count + ":" + definition.content + ":{{revision}}";
            }
        }
        """;
}
