using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Audio;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Editor.Application;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.ScriptExecution;
using Inno.Input.Runtime;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Reload;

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
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(observeEngine: value => engine = value, withExecutionWorker: true),
            (
                product,
                resources
            ) =>
            {
                EditorConsole console = resources.Own(new EditorConsole(product.engine.logs, product.engine.diagnostics));
                console.Start();
                play = CreatePlayLoop(product, gameInput, routing);
                return [console, routing, play];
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
        string audioRetirementLog = Path.Combine(m_project, "audio-retirement.log");
        var defaultAudio = new AudioProjectSettings();
        var editAudio = new EditAudioSuspension();
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(withExecutionWorker: true, audioRetirementLog: audioRetirementLog),
            (
                product,
                resources
            ) =>
            [
                routing,
                PreviewComposition(routing: routing),
                play = CreatePlayLoop(product, gameInput, routing, beginPublishedPlay: editAudio.Suspend)
            ]
        );
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        PlayCounterSystem original = source.AddSystem<PlayCounterSystem>();
        original.readAudioState = true;
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(new EditorActionRequest("play-mode/pause")).status);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.True(editAudio.suspended);
        EditorObjectReference scene = WaitForPlayScene(host, play);
        Assert.Equal(source.identity.persistentID, scene.persistentID);
        Assert.NotEqual(EditorObjectReference.Capture(source).runtimeIdentity.domainID, scene.runtimeIdentity.domainID);
        Assert.False(host.interactions.TryResolveIdentity(scene.runtimeIdentity, out _));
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
        EditorActionResult counted = AwaitPlayAction(
            host,
            play,
            host.interactions.Execute(
                RunUntil(host, system.reference, EditorRunUntilComparison.Equal, checked((int)stepped.frameCount), 1)
            )
        );
        Assert.True(counted.succeeded, counted.message);
        Assert.Equal("0", counted.values["frames"]);
        EditorActionResult audio = AwaitPlayAction(
            host,
            play,
            host.interactions.Execute(
                host.interactions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = nameof(PlayCounterSystem.audioIsMuted), value = "true", maxFrames = 1 },
                    [system.reference]
                )
            )
        );
        Assert.True(audio.succeeded, audio.message);
        Assert.Equal("0", audio.values["frames"]);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/resume")).succeeded);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        EditorPlayModeSnapshot editing = PumpPlayMode(host, play, EditorPlayModeState.Editing);
        Assert.Empty(editing.scenes);
        Assert.False(editAudio.suspended);
        AssertAudioRetirements(defaultAudio.maxVoices);
        Assert.Equal(0, original.count);
        Assert.False(original.audioIsMuted);
        string[] transitions =
        [
            .. host.interactions.eventJournal.Read(0, [EditorEventKinds.PLAY_MODE], 1000).events.Select(static record => record.status)
        ];
        Assert.Contains(nameof(EditorPlayModeState.Playing), transitions);
        Assert.Equal(nameof(EditorPlayModeState.Editing), transitions[^1]);
        Assert.Throws<ArgumentException>(() => queries.GetSystems(scene));

        host.project.settings.SetProjectOverride(
            AudioProjectSettings.settingID,
            new AudioProjectSettings { maxVoices = 0 },
            []
        );
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot failed = PumpPlayMode(host, play, EditorPlayModeState.Failed);
        Assert.Contains("The script execution worker did not restore the scene set.", failed.failure);
        Assert.Empty(failed.scenes);
        Assert.False(editAudio.suspended);
        Assert.Equal(1, editAudio.suspensions);
        AssertAudioRetirements(defaultAudio.maxVoices, 0);

        const int RETRY_MAX_VOICES = 4;
        host.project.settings.SetProjectOverride(
            AudioProjectSettings.settingID,
            new AudioProjectSettings { maxVoices = RETRY_MAX_VOICES },
            []
        );
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.True(editAudio.suspended);
        editAudio.beforeResume = () => AssertAudioRetirements(defaultAudio.maxVoices, 0, RETRY_MAX_VOICES);
        editAudio.retryResume = true;
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        Assert.Empty(PumpPlayMode(host, play, EditorPlayModeState.Editing).scenes);
        Assert.False(editAudio.suspended);
        Assert.Equal(1, editAudio.resumeRetries);
        AssertAudioRetirements(defaultAudio.maxVoices, 0, RETRY_MAX_VOICES);
        Assert.Equal(0, original.count);

        void AssertAudioRetirements(params int[] expectedVoices)
            => Assert.Equal(
                expectedVoices.Select(voices => FormattableString.Invariant($"{voices}:{AudioDeviceState.Disposed}")),
                File.ReadAllLines(audioRetirementLog)
            );
    }

    [Fact]
    public void PlayHierarchyMoveStaysInThePlayWorldAndRetiresItsReferencesOnExit()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(withExecutionWorker: true),
            (
                product,
                resources
            ) => [routing, play = CreatePlayLoop(product, gameInput, routing)]
        );
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        GameObject parent = host.CreateObject(source);
        GameObject child = host.CreateObject(source);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        EditorObjectReference scene = WaitForPlayScene(host, play);
        long frame = QueryPlayMode(host).frameCount;
        SceneObjectSnapshot parentView = queries!.GetObjects(scene).Single(
            item => item.reference.persistentID == parent.identity.persistentID
        );
        SceneObjectSnapshot childView = queries.GetObjects(scene).Single(
            item => item.reference.persistentID == child.identity.persistentID
        );
        Assert.Null(Assert.Single(queries.GetComponents(childView.reference)).isEnabled);
        var placement = new SceneObjectMove
        {
            expectedHierarchyRevision = parentView.hierarchyRevision
        };
        EditorActionRequest move = host.interactions.CreateRequest(
            SceneActionIDs.MOVE_GAME_OBJECTS,
            placement,
            [childView.reference, parentView.reference]
        );
        long moveCursor = host.interactions.eventJournal.latestCursor;
        EditorActionResult pending = host.interactions.Execute(move);
        Assert.Equal(EditorActionStatus.Running, pending.status);
        Assert.Empty(host.interactions.eventJournal.Read(moveCursor, [EditorEventKinds.ACTION], 10).events);
        EditorActionResult moved = AwaitPlayAction(host, play, pending);
        Assert.True(moved.succeeded, moved.message);
        Assert.True(
            SpinWait.SpinUntil(() =>
            {
                play.Tick(0f);
                host.Update(0f);
                return !queries.IsHierarchyCurrent(parentView);
            }, TimeSpan.FromSeconds(10))
        );
        Assert.Equal(frame, QueryPlayMode(host).frameCount);
        Assert.False(queries.IsHierarchyCurrent(parentView));
        SceneObjectSnapshot movedChild = queries.GetObjects(scene).Single(item => item.reference == childView.reference);
        Assert.Equal(parentView.reference, movedChild.parent);
        Assert.Null(child.transform.parent);

        host.Update(0f);
        EditorEventRecord completed = Assert.Single(
            host.interactions.eventJournal.Read(moveCursor, [EditorEventKinds.ACTION], 10).events
        );
        Assert.Equal(SceneActionIDs.MOVE_GAME_OBJECTS, completed.name);
        Assert.Equal(nameof(EditorActionStatus.Succeeded), completed.status);

        long rejectedCursor = host.interactions.eventJournal.latestCursor;
        Assert.False(AwaitPlayAction(host, play, host.interactions.Execute(move)).succeeded);
        host.Update(0f);
        Assert.Empty(host.interactions.eventJournal.Read(rejectedCursor, [EditorEventKinds.ACTION], 10).events);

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
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(observeEngine: value => engine = value, withExecutionWorker: true),
            (
                product,
                resources
            ) => [routing, play = CreatePlayLoop(product, gameInput, routing)]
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
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Editing);
    }

    [Fact]
    public void PlayModeFailsWhenTheExecutionWorkerCannotStart()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(withExecutionWorker: true),
            (
                product,
                resources
            ) => [
                routing,
                play = CreatePlayLoop(product, gameInput, routing, static () => throw new InvalidOperationException("worker unavailable"))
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
        Assert.Contains("worker unavailable", snapshot.failure);
    }

    private static EditorPlayModeLoop CreatePlayLoop(
        EditorProductSession product,
        EventInputSource input,
        EditorViewportInputs routing,
        Func<ScriptExecutionSession>? createSession = null,
        Action<LifetimeScope>? beginPublishedPlay = null
    ) => new()
    {
        execution = new EditorPlayExecutionOptions
        {
            createSession = createSession ?? (() => new ScriptExecutionSession(product.project, product.execution!)),
            inputBackend = new InputBackend(input.CreateBackend),
            encodeInput = new EditorExecutionInput().Encode,
            beginPublishedPlay = beginPublishedPlay,
            releaseOutput = () =>
            {
                routing.ReleaseFocus(EditorViewportInputs.GAME_VIEW);
                routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 0, 0, 0);
            }
        }
    };

    private static EditorObjectReference WaitForPlayScene(
        InteractionFixture host,
        EditorPlayModeLoop play
    ) {
        EditorObjectReference[] scenes = [];
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    play.Tick(1f / 60f);
                    host.Update(1f / 60f);
                    scenes = QueryPlayMode(host).scenes.ToArray();
                    return scenes.Length != 0;
                },
                TimeSpan.FromSeconds(10)
            )
        );
        return Assert.Single(scenes);
    }

    private static EditorActionResult AwaitPlayAction(
        InteractionFixture host,
        EditorPlayModeLoop play,
        EditorActionResult result
    ) {
        if (result.completion is not { } completion)
        {
            return result;
        }
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    play.Tick(0f);
                    host.Update(0f);
                    return completion.IsCompleted;
                },
                TimeSpan.FromSeconds(10)
            )
        );
        return completion.GetAwaiter().GetResult();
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
            Thread.Sleep(1);
        }
        throw new TimeoutException($"Play Mode did not reach {expected}: {QueryPlayMode(host).failure}");
    }

    private sealed class EditAudioSuspension : IDisposable
    {
        public void Dispose()
        {
            beforeResume?.Invoke();
            if (retryResume)
            {
                retryResume = false;
                resumeRetries++;
                throw new RetirementPendingException("Edit audio is not ready to resume.");
            }
            suspended = false;
        }

        internal bool suspended { get; private set; }
        internal int suspensions { get; private set; }
        internal int resumeRetries { get; private set; }
        internal Action? beforeResume { get; set; }
        internal bool retryResume { get; set; }

        internal void Suspend(LifetimeScope resources)
        {
            resources.Own(this);
            suspended = true;
            suspensions++;
        }
    }
}
