using System;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Mathematics;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SeededWorldsStepFramesAndRunUntilAPropertyCondition()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        using var gameInput = new EventInputSource(0);
        EditorPlayModeLoop play = null!;
        using InteractionFixture host = OpenInteractions(
            CreateOptions(withExecutionWorker: true),
            (
                product,
                resources
            ) => [
                routing,
                PreviewComposition(routing: routing),
                play = CreatePlayLoop(product, gameInput, routing)
            ]
        );
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        source.CreateObject("Probe").transform.localPosition = new Vector3(1, 2, 3);
        using EditorActionClient client = host.interactions.CreateClient();
        EditorActionResult started = client.Execute(
            host.interactions.CreateRequest(
                EditorPreviewActionIDs.START,
                new EditorPreviewStart { paused = true, randomSeed = 42 },
                [EditorObjectReference.Capture(source)]
            )
        );
        GameScene preview = ResolvePreview(host, started);
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        Assert.Equal(42, Assert.Single(previews!.Capture()).randomSeed);
        PreviewCounterSystem system = Assert.IsType<PreviewCounterSystem>(Assert.Single(preview.GetSystems()));
        int before = system.count;
        Assert.True(
            AwaitPlayAction(
                host,
                play,
                client.Execute(
                    host.interactions.CreateRequest(EditorPreviewActionIDs.STEP, new EditorFrameStep { frames = 3 }, started.objects)
                )
            ).succeeded
        );
        Assert.Equal(before + 3, system.count);
        Assert.Equal(
            EditorActionStatus.InvalidArguments,
            client.Execute(
                host.interactions.CreateRequest(EditorPreviewActionIDs.STEP, new EditorFrameStep { frames = 0 }, started.objects)
            ).status
        );
        EditorObjectReference counter = EditorObjectReference.Capture(system);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.RESUME, started.objects)).succeeded);
        EditorActionResult alreadyMet = AwaitPlayAction(
            host,
            play,
            client.Execute(RunUntil(host, counter, EditorRunUntilComparison.Equal, system.count, 1))
        );
        Assert.True(alreadyMet.succeeded, alreadyMet.message);
        Assert.Equal("0", alreadyMet.values["frames"]);
        Assert.True(Assert.Single(previews.Capture()).paused);

        EditorActionResult timedOut = AwaitPlayAction(
            host,
            play,
            client.Execute(
                host.interactions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = "count", value = "-1", timeoutSeconds = float.Epsilon },
                    [counter]
                )
            )
        );
        Assert.Equal(EditorActionStatus.Canceled, timedOut.status);
        Assert.Equal(before + 3, system.count);
        EditorActionResult reached = AwaitPlayAction(
            host,
            play,
            client.Execute(RunUntil(host, counter, EditorRunUntilComparison.GreaterOrEqual, before + 10, 100))
        );
        Assert.True(reached.succeeded, reached.message);
        Assert.Equal("7", reached.values["frames"]);
        Assert.Equal(before + 10, system.count);
        EditorActionResult missed = AwaitPlayAction(
            host,
            play,
            client.Execute(RunUntil(host, counter, EditorRunUntilComparison.Equal, -1, 2))
        );
        Assert.Equal(EditorActionStatus.Failed, missed.status);
        Assert.Contains("after 2 frames", missed.message);
        Assert.Equal(before + 12, system.count);
        EditorActionResult unknown = AwaitPlayAction(
            host,
            play,
            client.Execute(
                host.interactions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = "missing", value = "1" },
                    [counter]
                )
            )
        );
        Assert.Equal(EditorActionStatus.InvalidArguments, unknown.status);
        EditorObjectReference probe = EditorObjectReference.Capture(Assert.IsType<GameObject>(preview.FindObject("Probe")).transform);
        EditorActionResult member = AwaitPlayAction(
            host,
            play,
            client.Execute(
                host.interactions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = "localPosition.y", value = "2", maxFrames = 1 },
                    [probe]
                )
            )
        );
        Assert.True(member.succeeded, member.message);
        Assert.Equal("0", member.values["frames"]);
        Assert.Equal("2", member.values["value"]);
        EditorActionResult absent = AwaitPlayAction(
            host,
            play,
            client.Execute(
                host.interactions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = "localPosition.w", value = "2", maxFrames = 1 },
                    [probe]
                )
            )
        );
        Assert.Equal(EditorActionStatus.InvalidArguments, absent.status);
        Assert.Contains("member path", absent.message);
        Assert.Equal(
            EditorActionStatus.TargetUnavailable,
            host.interactions.Execute(RunUntil(host, counter, EditorRunUntilComparison.Equal, 0, 1)).status
        );
        client.Dispose();

        Assert.True(source.RemoveSystem(Assert.Single(source.GetSystems())));
        _ = source.AddSystem<PlayCounterSystem>();
        Assert.True(
            host.interactions.Execute(
                host.interactions.CreateRequest("play-mode/enter", new EditorPlayModeEnter { randomSeed = 9 })
            ).succeeded
        );
        EditorPlayModeSnapshot playing = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        Assert.Equal(9, playing.randomSeed);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        long frame = QueryPlayMode(host).frameCount;
        Assert.True(
            AwaitPlayAction(
                host,
                play,
                host.interactions.Execute(host.interactions.CreateRequest("play-mode/step", new EditorFrameStep { frames = 4 }))
            ).succeeded
        );
        Assert.Equal(frame + 4, QueryPlayMode(host).frameCount);
        EditorObjectReference playScene = WaitForPlayScene(host, play);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        EditorObjectReference playSystem = Assert.Single(queries!.GetSystems(playScene)).reference;
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/resume")).succeeded);
        EditorActionResult played = AwaitPlayAction(
            host,
            play,
            host.interactions.Execute(
                RunUntil(host, playSystem, EditorRunUntilComparison.GreaterOrEqual, checked((int)frame + 9), 50)
            )
        );
        Assert.True(played.succeeded, played.message);
        // The resumed world keeps advancing until run-until pauses it, so only the frames run-until submitted itself
        // are counted and the takeover frame depends on timing.
        long stepped = long.Parse(played.values["frames"], System.Globalization.CultureInfo.InvariantCulture);
        long reachedFrame = long.Parse(played.values["frame"], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(stepped, 0, 5);
        Assert.True(reachedFrame - stepped >= frame + 4);
        Assert.True(stepped == 0 ? reachedFrame >= frame + 9 : reachedFrame == frame + 9);
        EditorPlayModeSnapshot paused = QueryPlayMode(host);
        Assert.True(paused.paused);
        Assert.Equal(reachedFrame, paused.frameCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Editing);
    }

    private static EditorActionRequest RunUntil(
        InteractionFixture host,
        EditorObjectReference target,
        EditorRunUntilComparison comparison,
        int value,
        int maxFrames
    ) => host.interactions.CreateRequest(
        "runtime/run-until",
        new EditorRunUntil
        {
            property = "count",
            comparison = comparison,
            value = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            maxFrames = maxFrames
        },
        [target]
    );
}
