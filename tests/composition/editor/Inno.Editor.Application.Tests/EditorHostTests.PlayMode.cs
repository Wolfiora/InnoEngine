using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Core.Logging;
using Inno.Editor.Application;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Input.Runtime;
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
        using EditorHost host = OpenTestHost(
            CreateOptions(observeEngine: value => engine = value, playMode: PlayModeComposition(gameInput, routing))
        );
        host.scenes.LoadNewSceneAdditive();
        const string C_ORDINARY = "Ordinary log before Play.";
        const string C_DIAGNOSTIC = "An active diagnostic before Play.";
        engine.logs.CreateLogger<EditorHostTests>().Write(LogLevel.Error, C_ORDINARY);
        engine.logs.Flush();
        CoreDiagnostics.Set(
            nameof(SharedProductWiresClearOnPlayWithoutDroppingActiveDiagnostics),
            [Diagnostic.Error("ACTIVE", C_DIAGNOSTIC)]
        );
        Assert.Contains(ReadMessages(), value => value == C_ORDINARY);
        Assert.Contains(ReadMessages(), value => value == C_DIAGNOSTIC);

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        PumpPlayMode(host, EditorPlayModeState.Playing);

        string[] remaining = ReadMessages();
        Assert.DoesNotContain(remaining, value => value == C_ORDINARY);
        Assert.Contains(remaining, value => value == C_DIAGNOSTIC);

        string[] ReadMessages()
            => Assert
                .IsAssignableFrom<EditorLogSnapshot[]>(
                    host.interactions.CaptureQuery(new EditorQueryRequest("editor/logs", argumentJson: """{"afterSequence":0}""")).value
                )
                .Select(entry => entry.message)
                .ToArray();
    }

    [Fact]
    public void WindowlessPlayModeEntersPausesStepsAndDiscardsItsWorld()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        using EditorHost host = OpenTestHost(CreateOptions(playMode: PlayModeComposition(gameInput, routing)));
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene source = host.scenes.LoadNewSceneAdditive();
        PreviewCounterSystem original = source.AddSystem<PreviewCounterSystem>();
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(new EditorActionRequest("play-mode/pause")).status);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot playing = PumpPlayMode(host, EditorPlayModeState.Playing);
        EditorObjectReference scene = Assert.Single(playing.scenes);
        Assert.Equal(source.identity.persistentID, scene.persistentID);
        Assert.NotEqual(EditorObjectReference.Capture(source).runtimeIdentity.domainID, scene.runtimeIdentity.domainID);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        long paused = QueryPlayMode(host).frameCount;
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
        EditorPlayModeSnapshot editing = PumpPlayMode(host, EditorPlayModeState.Editing);
        Assert.Empty(editing.scenes);
        Assert.Equal(0, original.count);
        string[] transitions =
        [
            .. host.interactions.eventJournal.Read(0, [EditorEventKinds.C_PLAY_MODE], 1000).events.Select(static record => record.status)
        ];
        Assert.Contains(nameof(EditorPlayModeState.Playing), transitions);
        Assert.Equal(nameof(EditorPlayModeState.Editing), transitions[^1]);
        Assert.Throws<ArgumentException>(() => queries.GetSystems(scene));
    }

    [Fact]
    public void PlayModeDoesNotMuteWhenRequiredAudioDeviceCreationFails()
    {
        using var gameInput = new EventInputSource(0);
        using var routing = new EditorViewportInputs(static _ => null);
        EditorPlayModeHostOptions play = PlayModeComposition(gameInput, routing);
        play = new EditorPlayModeHostOptions
        {
            inputs = play.inputs,
            createAudioDevice = static () => throw new InvalidOperationException("offline audio unavailable"),
            allowMutedDeviceFallback = false,
            createSubsystems = play.createSubsystems
        };
        using EditorHost host = OpenTestHost(CreateOptions(playMode: play));

        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        EditorPlayModeSnapshot snapshot = QueryPlayMode(host);
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(2)
               && snapshot.state != EditorPlayModeState.Failed
               && snapshot.state != EditorPlayModeState.Playing
        ) {
            host.Update(1f / 60f);
            snapshot = QueryPlayMode(host);
            Thread.Sleep(1);
        }

        Assert.Equal(EditorPlayModeState.Failed, snapshot.state);
        Assert.Contains("offline audio unavailable", snapshot.failure);
    }

    private static EditorPlayModeHostOptions PlayModeComposition(
        EventInputSource input,
        EditorViewportInputs viewportInputs
    ) => new()
{
    inputs = viewportInputs,
    createAudioDevice = static () => new MutedAudioDevice(),
    createSubsystems = (
        session,
        audio
    ) =>
    [
        RuntimeSubsystemBinding.For<InputRuntime>(_ => new InputRuntime(input.CreateBackend(), session.identities, session.events)),
        RuntimeSubsystemBinding.For<StorageRuntime>(_ => new StorageRuntime(new TransientApplicationStorage())),
        audio
    ]
};

    private static EditorPlayModeSnapshot QueryPlayMode(EditorHost host)
        => Assert.IsType<EditorPlayModeSnapshot>(host.interactions.CaptureQuery(new EditorQueryRequest("play-mode/state")).value);

    private static EditorPlayModeSnapshot PumpPlayMode(
        EditorHost host,
        EditorPlayModeState expected
    ) {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromMinutes(2))
        {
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
