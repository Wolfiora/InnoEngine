using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Core.Input;
using Inno.Editor.Application;
using Inno.Editor.Automation;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Scene;
using Inno.Testing.Runtime;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void RuntimeInputReachesOnlyTheTargetPreviewAndPlayWorlds()
    {
        using var routing = new EditorViewportInputs(static _ => null);
        using var gameInput = new EventInputSource(0);
        using IDisposable gameView = routing.Register(
            EditorViewportInputs.GAME_VIEW,
            gameInput.ProcessEvent,
            () => gameInput.textInputRequest,
            () => gameInput.connectedGamepads
        );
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
        Guid automationSession = Guid.NewGuid();
        using var automation = new EditorAutomationDispatcher(automationSession, host.interactions);
        JsonElement emptyMonitor = ReadInputMonitor(automation, automationSession);
        Assert.Equal(0, emptyMonitor.GetProperty("frameIndex").GetInt64());
        Assert.Empty(emptyMonitor.GetProperty("devices").EnumerateArray());
        GameScene source = host.scenes.LoadNewSceneAdditive();
        _ = source.AddSystem<PreviewCounterSystem>();
        using EditorActionClient owner = host.interactions.CreateClient();
        using EditorActionClient other = host.interactions.CreateClient();
        EditorActionResult first = StartPreview(host, owner, source, 1);
        EditorActionResult second = StartPreview(host, other, source, 1);
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        string firstViewport = "inno.editor.preview."
                               + previews!.Capture().Single(value => value.clientID == owner.id).id.ToString("N");
        routing.ReportOutput(firstViewport, 11, 200, 300);
        Assert.Equal(11UL, previews.Capture().Single(value => value.clientID == owner.id).outputGeneration);
        PreviewCounterSystem firstSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, first).GetSystems()));
        PreviewCounterSystem secondSystem = Assert.IsType<PreviewCounterSystem>(Assert.Single(ResolvePreview(host, second).GetSystems()));
        EditorActionResult foreign = other.Execute(InputRequest(host, EditorRuntimeInputKind.KeyDown, first, 11));
        Assert.Equal(EditorActionStatus.Conflict, foreign.status);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.FocusAcquire, first, 11)).succeeded);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.KeyDown, first, 11)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, first.objects)).succeeded);
        Assert.True(other.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, second.objects)).succeeded);
        Assert.True(firstSystem.keyDown);
        Assert.False(secondSystem.keyDown);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.KeyUp, first, 11)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, first.objects)).succeeded);
        Assert.False(firstSystem.keyDown);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.KeyDown, first, 11)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, first.objects)).succeeded);
        Assert.True(firstSystem.keyDown);
        Assert.True(owner.Execute(InputRequest(host, EditorRuntimeInputKind.FocusRelease, first, 11)).succeeded);
        Assert.True(owner.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, first.objects)).succeeded);
        Assert.False(firstSystem.keyDown);
        owner.Dispose();
        other.Dispose();
        Assert.True(source.RemoveSystem(Assert.Single(source.GetSystems())));
        _ = source.AddSystem<PlayCounterSystem>();
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/enter")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Playing);
        const ulong INITIAL_PLAY_GENERATION = 19;
        const ulong RESIZED_PLAY_GENERATION = 20;
        routing.ReportOutput(EditorViewportInputs.GAME_VIEW, INITIAL_PLAY_GENERATION, 640, 360);
        EditorPlayModeSnapshot playing = QueryPlayMode(host);
        Assert.Equal(INITIAL_PLAY_GENERATION, playing.outputGeneration);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/pause")).succeeded);
        EditorObjectReference playScene = WaitForPlayScene(host, play);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        EditorObjectReference playSystem = Assert.Single(queries!.GetSystems(playScene)).reference;
        using EditorActionClient playOwner = host.interactions.CreateClient();
        using EditorActionClient playOther = host.interactions.CreateClient();
        void StepPlay()
        {
            EditorActionResult result = host.interactions.Execute(new EditorActionRequest("play-mode/step"));
            Assert.True(result.succeeded, QueryPlayMode(host).failure ?? result.message);
        }
        EditorActionRequest PlayInput(EditorRuntimeInput input)
            => host.interactions.CreateRequest("runtime/input", input, [playScene]);
        void AssertPlayInput(
            string property,
            bool expected
        ) {
            EditorActionRequest read = host.interactions.CreateRequest(
                "runtime/run-until",
                new EditorRunUntil
                {
                    property = property,
                    value = expected ? "true" : "false",
                    maxFrames = 1
                },
                [playSystem]
            );
            EditorActionResult result = AwaitPlayAction(host, play, host.interactions.Execute(read));
            Assert.True(result.succeeded, result.message);
            Assert.Equal("0", result.values["frames"]);
        }
        Assert.True(
            playOwner.Execute(
                host.interactions.CreateRequest(
                    "runtime/input",
                    new EditorRuntimeInput
                    {
                        kind = EditorRuntimeInputKind.FocusAcquire,
                        outputGeneration = INITIAL_PLAY_GENERATION
                    },
                    [playScene]
                )
            ).succeeded
        );
        EditorActionResult crossClientFocus = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.FocusAcquire,
                outputGeneration = INITIAL_PLAY_GENERATION
            })
        );
        Assert.Equal(EditorActionStatus.Conflict, crossClientFocus.status);
        EditorActionResult crossClientInput = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.KeyDown,
                key = KeyCode.A,
                outputGeneration = INITIAL_PLAY_GENERATION
            })
        );
        Assert.Equal(EditorActionStatus.Conflict, crossClientInput.status);
        Guid gamepad = Guid.NewGuid();
        Assert.True(
            playOwner.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.GamepadConnect,
                    gamepad = gamepad,
                    outputGeneration = INITIAL_PLAY_GENERATION
                })
            ).succeeded
        );
        Assert.True(
            playOwner.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.GamepadValue,
                    gamepad = gamepad,
                    control = GamepadControl.South,
                    value = 1,
                    outputGeneration = INITIAL_PLAY_GENERATION
                })
            ).succeeded
        );
        Assert.Contains(gamepad, gameInput.connectedGamepads);
        EditorActionResult injected = playOwner.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.KeyDown,
                key = KeyCode.A,
                outputGeneration = INITIAL_PLAY_GENERATION
            })
        );
        Assert.True(injected.succeeded, injected.message);
        StepPlay();
        AssertPlayInput(nameof(PlayCounterSystem.keyDown), true);
        AssertPlayInput(nameof(PlayCounterSystem.gamepadSouthDown), true);
        JsonElement monitor = ReadInputMonitor(automation, automationSession);
        Assert.Equal(play.inputSnapshot.frameIndex, monitor.GetProperty("frameIndex").GetInt64());
        JsonElement device = Assert.Single(monitor.GetProperty("devices").EnumerateArray());
        Assert.Equal(Gamepad.TYPE_ID, device.GetProperty("typeID").GetString());
        Assert.Equal(1d, device.GetProperty("controls").GetProperty(Gamepad.GetControlID(GamepadControl.South)).GetDouble());
        playOwner.Dispose();
        Assert.Empty(gameInput.connectedGamepads);
        StepPlay();
        Assert.Empty(ReadInputMonitor(automation, automationSession).GetProperty("devices").EnumerateArray());
        AssertPlayInput(nameof(PlayCounterSystem.keyDown), false);
        AssertPlayInput(nameof(PlayCounterSystem.gamepadSouthDown), false);
        routing.ReportOutput(EditorViewportInputs.GAME_VIEW, RESIZED_PLAY_GENERATION, 640, 360);
        EditorPlayModeSnapshot resized = QueryPlayMode(host);
        Assert.Equal(RESIZED_PLAY_GENERATION, resized.outputGeneration);
        EditorActionResult staleFocus = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.FocusAcquire,
                outputGeneration = INITIAL_PLAY_GENERATION
            })
        );
        Assert.Equal(EditorActionStatus.Conflict, staleFocus.status);
        Assert.Contains("stale", staleFocus.message);
        EditorActionResult stalePointer = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.PointerMove,
                outputGeneration = INITIAL_PLAY_GENERATION,
                x = 12,
                y = 15
            })
        );
        Assert.Equal(EditorActionStatus.Conflict, stalePointer.status);
        Assert.Contains("stale", stalePointer.message);
        Assert.True(
            playOther.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.FocusAcquire,
                    outputGeneration = RESIZED_PLAY_GENERATION
                })
            ).succeeded
        );
        EditorActionResult nonFinitePointer = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.PointerMove,
                outputGeneration = RESIZED_PLAY_GENERATION,
                x = float.NaN,
                y = 0
            })
        );
        Assert.Equal(EditorActionStatus.InvalidArguments, nonFinitePointer.status);
        EditorActionResult outOfBoundsPointer = playOther.Execute(
            PlayInput(new EditorRuntimeInput
            {
                kind = EditorRuntimeInputKind.PointerMove,
                outputGeneration = RESIZED_PLAY_GENERATION,
                x = 640,
                y = 0
            })
        );
        Assert.Equal(EditorActionStatus.InvalidArguments, outOfBoundsPointer.status);
        Assert.True(
            playOther.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.PointerMove,
                    outputGeneration = RESIZED_PLAY_GENERATION,
                    x = 639,
                    y = 359
                })
            ).succeeded
        );
        Guid nextGamepad = Guid.NewGuid();
        Assert.True(
            playOther.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.GamepadConnect,
                    gamepad = nextGamepad,
                    outputGeneration = RESIZED_PLAY_GENERATION
                })
            ).succeeded
        );
        Assert.True(
            playOther.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.GamepadValue,
                    gamepad = nextGamepad,
                    control = GamepadControl.South,
                    value = 1,
                    outputGeneration = RESIZED_PLAY_GENERATION
                })
            ).succeeded
        );
        Assert.True(
            playOther.Execute(
                PlayInput(new EditorRuntimeInput
                {
                    kind = EditorRuntimeInputKind.KeyDown,
                    key = KeyCode.A,
                    outputGeneration = RESIZED_PLAY_GENERATION
                })
            ).succeeded
        );
        StepPlay();
        AssertPlayInput(nameof(PlayCounterSystem.keyDown), true);
        AssertPlayInput(nameof(PlayCounterSystem.gamepadSouthDown), true);
        Assert.True(host.interactions.Execute(new EditorActionRequest("play-mode/exit")).succeeded);
        _ = PumpPlayMode(host, play, EditorPlayModeState.Editing);
        Assert.Empty(gameInput.connectedGamepads);
        using InputModule freshInput = ModuleFixture.Start<InputModule>(new InputBackend(gameInput.CreateBackend));
        freshInput.BeginFrame(default);
        Assert.Empty(freshInput.snapshot.devices);
        freshInput.EndFrame(default);
        _ = Assert.Throws<ArgumentException>(
            () => host.interactions.CreateRequest(
                "runtime/input",
                new EditorRuntimeInput { kind = EditorRuntimeInputKind.KeyUp, key = KeyCode.A },
                [playScene]
            )
        );
    }

    private static JsonElement ReadInputMonitor(
        EditorAutomationDispatcher automation,
        Guid session
    ) {
        Task<EditorAutomationResponse> pending = automation.DispatchAsync(new EditorAutomationRequest
        {
            requestID = Guid.NewGuid(),
            sessionID = session,
            operation = "query",
            query = "input/monitor"
        });
        EditorAutomationResponse reply = pending.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        Assert.Equal("Succeeded", reply.status);
        return reply.data!.Value;
    }

    private static EditorActionRequest InputRequest(
        InteractionFixture host,
        EditorRuntimeInputKind kind,
        EditorActionResult preview,
        ulong outputGeneration
    ) => host.interactions.CreateRequest(
        "runtime/input",
        new EditorRuntimeInput { kind = kind, key = KeyCode.A, outputGeneration = outputGeneration },
        preview.objects
    );
}
