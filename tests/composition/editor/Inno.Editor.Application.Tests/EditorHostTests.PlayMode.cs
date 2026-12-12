using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Editor.Application;
using Inno.Editor.Audio;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Input.Runtime;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Storage.Runtime;

using CoreDiagnostics = Inno.Core.Diagnostics.Diagnostics;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SharedProductWiresClearOnPlayWithoutDroppingActiveDiagnostics()
    {
        EngineHost engine = null!;
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        var play = new EditorPlayModeLoop();
        using InteractionFixture host = OpenInteractions(
            CreateOptions(observeEngine: value => engine = value),
            (
                product,
                resources
            ) =>
            {
                EditorConsole console = resources.Own(new EditorConsole(product.engine.logs, product.engine.diagnostics));
                console.Start();
                return [console, routing, .. PlayServices(product, resources, gameInput, play)];
            }
        );
        host.scenes.LoadNewSceneAdditive();
        const string ORDINARY = "Ordinary log before Play.";
        const string DIAGNOSTIC = "An active diagnostic before Play.";
        engine.logs.CreateLogger<EditorHostTests>().Write(LogLevel.Error, ORDINARY);
        engine.logs.Flush();
        CoreDiagnostics.Set(
            nameof(SharedProductWiresClearOnPlayWithoutDroppingActiveDiagnostics),
            [Diagnostic.Error("ACTIVE", DIAGNOSTIC)]
        );
        Assert.Contains(ReadMessages(), value => value == ORDINARY);
        Assert.Contains(ReadMessages(), value => value == DIAGNOSTIC);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        PumpPlayMode(host, play, EditorPlayModeState.Playing);

        string[] remaining = ReadMessages();
        Assert.DoesNotContain(remaining, value => value == ORDINARY);
        Assert.Contains(remaining, value => value == DIAGNOSTIC);

        engine.logs.CreateLogger<EditorHostTests>().Write(LogLevel.Error, ORDINARY);
        engine.logs.Flush();
        Assert.Contains(ReadMessages(), value => value == ORDINARY);
        Assert.True(host.interactions.Execute(new EditorActionRequest(EditorConsoleActionIDs.CLEAR)).succeeded);
        string[] afterClear = ReadMessages();
        Assert.DoesNotContain(afterClear, value => value == ORDINARY);
        Assert.Contains(afterClear, value => value == DIAGNOSTIC);

        string[] ReadMessages()
            => Assert
                .IsAssignableFrom<EditorLogSnapshot[]>(
                    host.interactions.CaptureQuery(new EditorQueryRequest("editor/logs", argumentJson: """{"afterSequence":0}""")).value
                )
                .Select(entry => entry.message)
                .ToArray();
    }

    [Fact]
    public void PlayModeEntersPausesStepsAndDiscardsItsWorld()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        var play = new EditorPlayModeLoop();
        using InteractionFixture host = OpenInteractions(
            CreateOptions(),
            (
                product,
                resources
            ) => [routing, .. PlayServices(product, resources, gameInput, play)]
        );
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        PreviewCounterSystem original = source.AddSystem<PreviewCounterSystem>();
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(new EditorActionRequest("play-mode/pause")).status);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot playing = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        EditorObjectReference scene = Assert.Single(playing.scenes);
        Assert.Equal(source.identity.persistentID, scene.persistentID);
        Assert.NotEqual(EditorObjectReference.Capture(source).runtimeIdentity.domainID, scene.runtimeIdentity.domainID);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        long paused = QueryPlayMode(host).frameCount;
        play.Tick(0.1f);
        host.Update(0.1f);
        Assert.Equal(paused, QueryPlayMode(host).frameCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/step")).succeeded);
        EditorPlayModeSnapshot stepped = QueryPlayMode(host);
        Assert.True(stepped.paused);
        Assert.Equal(paused + 1, stepped.frameCount);
        SceneObjectSnapshot system = Assert.Single(queries!.GetSystems(scene));
        Assert.True(system.isEditable);
        Assert.NotEqual("0", queries.GetProperties(system.reference).Single(property => property.inspection.name == "count").json);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/resume")).succeeded);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        EditorPlayModeSnapshot editing = PumpPlayMode(host, play, EditorPlayModeState.Editing);
        Assert.Empty(editing.scenes);
        Assert.Equal(0, original.count);
        string[] transitions =
        [
            .. host.interactions.eventJournal.Read(0, [EditorEventKinds.PLAY_MODE], 1000).events.Select(static record => record.status)
        ];
        Assert.Contains(nameof(EditorPlayModeState.Playing), transitions);
        Assert.Equal(nameof(EditorPlayModeState.Editing), transitions[^1]);
        Assert.Throws<ArgumentException>(() => queries.GetSystems(scene));
    }

    [Fact]
    public void PlayHierarchyMoveStaysInThePlayWorldAndRetiresItsReferencesOnExit()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        var play = new EditorPlayModeLoop();
        using InteractionFixture host = OpenInteractions(
            CreateOptions(),
            (
                product,
                resources
            ) => [routing, .. PlayServices(product, resources, gameInput, play)]
        );
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        GameObject parent = edits!.CreateGameObject(source);
        GameObject child = edits.CreateGameObject(source);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorObjectReference scene = Assert.Single(PumpPlayMode(host, play, EditorPlayModeState.Playing).scenes);
        SceneObjectSnapshot parentView = queries!.GetObjects(scene).Single(
            item => item.reference.persistentID == parent.identity.persistentID
        );
        SceneObjectSnapshot childView = queries.GetObjects(scene).Single(
            item => item.reference.persistentID == child.identity.persistentID
        );
        var placement = new SceneObjectMove
        {
            scene = scene.persistentID,
            parent = parentView.reference.persistentID,
            expectedHierarchyRevision = parentView.hierarchyRevision
        };
        EditorActionRequest move = host.interactions.CreateRequest(
            SceneActionIDs.MOVE_GAME_OBJECTS,
            placement,
            [childView.reference]
        );
        EditorActionResult moved = host.interactions.Execute(move);
        Assert.True(moved.succeeded, moved.message);
        Assert.False(queries.IsHierarchyCurrent(parentView));
        SceneObjectSnapshot movedChild = queries.GetObjects(scene).Single(item => item.reference == childView.reference);
        Assert.Equal(parentView.reference, movedChild.parent);
        Assert.Null(child.transform.parent);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Editing);
        Assert.False(host.interactions.Execute(move).succeeded);
        Assert.Null(child.transform.parent);
    }

    [Fact]
    public void ContentPluginInstalledDuringPlayActivatesAfterStop()
    {
        EngineHost engine = null!;
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        var play = new EditorPlayModeLoop();
        using InteractionFixture host = OpenInteractions(
            CreateOptions(observeEngine: value => engine = value),
            (
                product,
                resources
            ) => [routing, .. PlayServices(product, resources, gameInput, play)]
        );
        host.scenes.LoadNewSceneAdditive();
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        PumpPlayMode(host, play, EditorPlayModeState.Playing);

        const string PLUGIN_ID = "tests.play-content";
        const string PACKAGE = "play-content.iplugin";
        string stagedPackage = Path.Combine(m_project, PACKAGE);
        using (ZipArchive archive = ZipFile.Open(stagedPackage, ZipArchiveMode.Create))
        {
            byte[] manifest = engine.serialization.Serialize(new PluginManifest
            {
                pluginId = PLUGIN_ID,
                displayName = "Play Content"
            });
            _ = archive.CreateEntry("Assets/");
            using Stream output = archive.CreateEntry("Plugin.inno").Open();
            output.Write(manifest);
        }
        File.Move(stagedPackage, Path.Combine(m_project, "Plugins", PACKAGE));

        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            play.Tick(1f / 60f);
            host.Update(1f / 60f);
            Assert.Empty(host.project.plugins.activePlugins);
            Thread.Sleep(10);
        }
        Assert.Equal(EditorPlayModeState.Playing, QueryPlayMode(host).state);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        PumpPlayMode(host, play, EditorPlayModeState.Editing);
        clock.Restart();
        while (host.project.plugins.activePlugins.Count == 0 && clock.Elapsed < TimeSpan.FromSeconds(10))
        {
            host.Update(1f / 60f);
            Thread.Sleep(10);
        }
        Assert.Equal(PLUGIN_ID, Assert.Single(host.project.plugins.activePlugins).manifest.pluginId);
    }

    [Fact]
    public void PlayModeDoesNotMuteWhenRequiredAudioDeviceCreationFails()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        var play = new EditorPlayModeLoop();
        using InteractionFixture host = OpenInteractions(
            CreateOptions(),
            (
                product,
                resources
            ) => [
                routing,
                .. PlayServices(
                    product,
                    resources,
                    gameInput,
                    play,
                    static () => throw new InvalidOperationException("offline audio unavailable")
                )
            ]
        );

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot snapshot = QueryPlayMode(host);
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(2)
               && snapshot.state != EditorPlayModeState.Failed
               && snapshot.state != EditorPlayModeState.Playing
        ) {
            play.Tick(1f / 60f);
            host.Update(1f / 60f);
            snapshot = QueryPlayMode(host);
            Thread.Sleep(1);
        }

        Assert.Equal(EditorPlayModeState.Failed, snapshot.state);
        Assert.Contains("offline audio unavailable", snapshot.failure);
    }

    private static object[] PlayServices(
        EditorProductSession product,
        LifetimeScope resources,
        EventInputSource input,
        EditorPlayModeLoop play,
        Func<IAudioDevice>? createAudioDevice = null
    ) {
        ScopedAssetLookup assets = product.project.assets.ForScope(AssetDeploymentScope.Runtime);
        EditorAudioHost audio = resources.Own(
            new EditorAudioHost(
                product.engine.types,
                product.project.assets,
                product.engine.diagnostics,
                createAudioDevice ?? (static () => new MutedAudioDevice()),
                static () => new AudioProjectSettings(),
                allowMutedDeviceFallback: false
            )
        );
        return
        [
            audio,
            play,
            new RuntimeSessionOptions
            {
                kind = RuntimeSessionKind.Play,
                applicationID = "inno.editor.play",
                fixedDeltaTime = 1f / 60f,
                maxFrameDeltaTime = 0.25f,
                maxFixedStepsPerFrame = 8,
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                createSubsystems = session =>
                [
                    RuntimeSubsystemBinding.For<InputRuntime>(
                        _ => new InputRuntime(input.CreateBackend(), session.identities, session.events)
                    ),
                    RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage())),
                    audio.BindRuntimeSubsystem(session)
                ],
                assetLookup = assets,
                referenceResolvers = [assets]
            }
        ];
    }

    private static EditorPlayModeSnapshot QueryPlayMode(InteractionFixture host)
        => Assert.IsType<EditorPlayModeSnapshot>(host.interactions.CaptureQuery(new EditorQueryRequest("play-mode/state")).value);

    private static EditorPlayModeSnapshot PumpPlayMode(
        InteractionFixture host,
        EditorPlayModeLoop play,
        EditorPlayModeState expected
    ) {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(2))
        {
            play.Tick(1f / 60f);
            host.Update(1f / 60f);
            EditorPlayModeSnapshot snapshot = QueryPlayMode(host);
            if (snapshot.state == expected)
            {
                return snapshot;
            }
            Assert.True(snapshot.state != EditorPlayModeState.Failed, snapshot.failure);
        }
        throw new TimeoutException($"Play Mode did not reach {expected}: {QueryPlayMode(host).failure}");
    }
}
