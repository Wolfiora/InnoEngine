using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Animation;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Editor.Animation;
using Inno.Editor.Application;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;
using Inno.Editor.ScriptExecution;
using Inno.Editor.Scripting;
using Inno.Extensibility.Types;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

public sealed class AnimationPlayExecutionTests
{
    [Fact]
    public void PausedWorkerRebindsPlaybackAndRejectsHistoryAfterControllerRestart()
    {
        string project = Directory.CreateTempSubdirectory("InnoAnimationPlay").FullName;
        string script = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName, "Probe.cs");
        try
        {
            WriteScript("1");
            using var resources = new LifetimeScope();
            using EditorProductSession product = EditorProductSession.Open(CreateOptions(project), resources);
            using IDisposable scope = product.EnterExecutionScope();
            using var input = new EventInputSource(0);
            using var routing = new EditorViewportInputs(static _ => null);
            using IDisposable endpoint = routing.Register(
                EditorViewportInputs.GAME_VIEW,
                input.ProcessEvent,
                () => input.textInputRequest,
                () => input.connectedGamepads
            );
            using var audio = new EditorAudioHost(
                product.engine.types,
                product.project.assets,
                product.engine.diagnostics,
                static () => new MutedAudioDevice(),
                static () => new AudioProjectSettings(),
                allowMutedDeviceFallback: false
            );
            ScriptExecutionSession? world = null;
            var loop = new EditorPlayModeLoop
            {
                execution = new EditorPlayExecutionOptions
                {
                    createSession = () => world = new ScriptExecutionSession(product.project, product.execution!),
                    createInput = input.CreateBackend,
                    encodeInput = new EditorExecutionInput().Encode,
                    releaseOutput = static () => {}
                }
            };
            var previews = new EditorPreviewOptions
            {
                execution = loop.execution,
                inputs = routing,
                createSubsystems = static (
                    session,
                    lifetime,
                    _
                ) =>
                {
                    EventInputSource source = lifetime.Own(new EventInputSource(0));
                    return [RuntimeSubsystemBinding.For<InputRuntime>(
                        _ => new InputRuntime(source.CreateBackend(), session.identities, session.events)
                    )];
                }
            };
            var options = new RuntimeSessionOptions { kind = RuntimeSessionKind.Play, applicationID = "inno.editor.play" };
            using EditorInteractionRuntime runtime = product.CreateInteractionRuntime([loop, input, routing, audio, options, previews]);
            runtime.Start();
            IEditorInteractionHost actions = runtime.interactions;
            Assert.True(actions.TryGetModule(out IEditorScriptCompilation? scripting));
            float elapsed = 0;
            Compile(ScriptCompilationTicketState.Succeeded);
            GameScene scene = product.scenes.LoadNewSceneAdditive();
            Assert.True(actions.TryGetModule(out SceneEdits? edits));
            GameObject owner = edits!.CreateGameObject(scene);
            EditorActionResult added = actions.Execute(
                actions.CreateRequest(
                    SceneActionIDs.ADD_COMPONENT,
                    new TypeRef(new Guid("7328b3d4-8faf-48ec-ba1d-8383879b05dd")),
                    new[] { EditorObjectReference.Capture(owner) }
                )
            );
            Assert.True(added.succeeded, added.message);
            Guid probe = Assert.Single(added.objects).persistentID;
            var speed = new AnimationParameter { isFloat = true, name = "Speed", defaultFloat = 2f };
            var idle = new AnimationState();
            var run = new AnimationState { speed = 2f };
            var blend = new AnimationTransition { from = idle.id, to = run.id, durationSeconds = 1000f };
            AssetPath path = AssetPath.Project("Movement.ianimation");
            var controller = new AnimationAsset
            {
                parameters = [speed],
                defaultState = idle.id,
                states = [idle, run],
                transitions = [blend]
            };
            Assert.True(product.project.assets.Save(path, controller));
            AnimationControllerStarter starter = owner.AddComponent<AnimationControllerStarter>();
            starter.controller = product.project.assets.Load<AnimationAsset>(path);
            Guid starterID = starter.identity.persistentID;
            Guid assetID = starter.controller!.identity.persistentID;
            Execute("enter");
            PumpUntil(() => State().state == EditorPlayModeState.Playing);
            Execute("pause");
            Execute("step");
            Execute("step");
            ScriptExecutionIdentity first = world!.active!.Value;
            Assert.Equal("7", world.ReadProperty(probe, "sample"));
            AnimationLivePlayback stale = Observe(2f);
            Assert.NotEqual(Guid.Empty, stale.playbackID);
            Assert.Equal(blend.id, stale.playbackStatus.transition);
            SetSpeed(stale.playbackID, 9f);
            Assert.Equal(stale.playbackStatus, Observe(9f).playbackStatus);

            Assert.NotNull(edits.AccessPlayComponent(starterID, Restart));
            // The first step restarts the controller; the second advances its new transition.
            Execute("step");
            Execute("step");
            AnimationLivePlayback live = Observe(2f);
            Assert.NotEqual(stale.playbackID, live.playbackID);
            Assert.Equal("Set Animation Parameter", actions.history.undoName);
            Assert.False(actions.history.canUndo);
            Assert.False(actions.history.Undo().succeeded);
            Assert.Equal(live.playbackStatus, Observe(2f).playbackStatus);
            EditorActionResult rejected = actions.Execute(
                actions.CreateRequest(
                    "animation/set-playback-parameter",
                    new AnimationPlaybackParameterEdit(assetID, stale.playbackID, speed with { defaultFloat = 5f }),
                    [EditorObjectReference.Capture(PlayOwner())]
                )
            );
            Assert.False(rejected.succeeded);

            long paused = State().frameCount;
            SetSpeed(live.playbackID, 9f);
            AnimationControllerStatus status = Observe(9f).playbackStatus;
            Assert.True(status.transitionProgress > 0f);

            WriteScript("invalid +");
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Failed);
            Assert.Equal(first, world.active);
            Assert.Equal(status, Observe(9f).playbackStatus);
            WriteScript("2");
            PumpUntil(() => world.isPreparing);
            Assert.True(actions.history.Undo().succeeded);
            Assert.Equal(status, Observe(2f).playbackStatus);
            PumpUntil(() => world.active != first && scripting!.state == EditorScriptCompilationState.Ready);
            Assert.Equal(paused, State().frameCount);
            AnimationLivePlayback handedOff = Observe(2f);
            Assert.Equal(live.playbackID, handedOff.playbackID);
            Assert.Equal(status, handedOff.playbackStatus);
            Assert.True(actions.history.Redo().succeeded);
            Assert.Equal(status, Observe(9f).playbackStatus);
            Assert.True(actions.history.Undo().succeeded);
            Assert.Equal(status, Observe(2f).playbackStatus);
            Assert.True(actions.history.Redo().succeeded);

            Execute("step");
            // The repaired binding doubles the frozen key. A restarted clip would also double the key itself.
            Assert.Equal("14", world.ReadProperty(probe, "sample"));
            AnimationLivePlayback advanced = Observe(9f);
            Assert.Equal(live.playbackID, advanced.playbackID);
            Assert.True(advanced.playbackStatus.transitionProgress > status.transitionProgress);
            Execute("exit");
            PumpUntil(() => State().state == EditorPlayModeState.Editing);
            Assert.Equal(-1, starter.started);

            static bool Restart(GameComponent component)
            {
                Assert.IsType<AnimationControllerStarter>(component).restarts++;
                return true;
            }

            GameObject PlayOwner() => Assert.IsType<AnimationControllerStarter>(edits.AccessPlayComponent(starterID)).gameObject;

            AnimationLivePlayback Observe(float expected)
            {
                EditorQueryResult result = actions.CaptureQuery(
                    new EditorQueryRequest(
                        "animation/playback",
                        [EditorObjectReference.Capture(PlayOwner())],
                        JsonSerializer.Serialize(assetID)
                    )
                );
                Assert.True(result.succeeded, result.message);
                AnimationLivePlayback player = Assert.IsType<AnimationLivePlayback>(result.value);
                Assert.True(player.TryGetFloat(speed.id, out float actual));
                Assert.Equal(expected, actual);
                return player;
            }

            void SetSpeed(
                Guid playbackID,
                float value
            ) {
                EditorActionResult change = actions.Execute(
                    actions.CreateRequest(
                        "animation/set-playback-parameter",
                        new AnimationPlaybackParameterEdit(assetID, playbackID, speed with { defaultFloat = value }),
                        [EditorObjectReference.Capture(PlayOwner())]
                    )
                );
                Assert.True(change.succeeded, change.message);
            }

            void Compile(ScriptCompilationTicketState expected)
            {
                IScriptCompilationTicket ticket = scripting!.RequestCompilation();
                PumpUntil(() => ticket.isCompleted);
                Assert.True(ticket.state == expected, ticket.status);
            }

            void Execute(string action)
            {
                EditorActionResult result = actions.Execute(new EditorActionRequest("play-mode/" + action));
                Assert.True(result.succeeded, result.message);
            }

            EditorPlayModeSnapshot State()
            {
                EditorQueryResult result = actions.CaptureQuery(new EditorQueryRequest("play-mode/state"));
                Assert.True(result.succeeded, result.message);
                return Assert.IsType<EditorPlayModeSnapshot>(result.value);
            }

            void PumpUntil(Func<bool> complete)
            {
                Stopwatch timer = Stopwatch.StartNew();
                while (!complete())
                {
                    const float DELTA = 1f / 60f;
                    loop.Tick(DELTA);
                    product.Update(DELTA);
                    elapsed += DELTA;
                    runtime.Update(new EditorFrame(DELTA, elapsed, true));
                    runtime.Flush();
                    product.DrainFrameBoundary();
                    EditorPlayModeSnapshot state = State();
                    Assert.True(state.state != EditorPlayModeState.Failed, state.failure);
                    Assert.True(timer.Elapsed < TimeSpan.FromSeconds(45), state.state.ToString());
                    Thread.Yield();
                }
            }
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }

        void WriteScript(string multiplier)
            => File.WriteAllText(script, $$"""
                using InnoEngine.Animation;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                using InnoEngine.Serialization;

                [StableTypeID("7328b3d4-8faf-48ec-ba1d-8383879b05dd")]
                public sealed class Probe : GameBehavior
                {
                    [SerializableProperty]
                    public int sample { get; set; }

                    [SerializableProperty]
                    public bool started { get; set; }

                    protected override void Update()
                    {
                        if (started) return;

                        var key = new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, 7f * {{multiplier}}));
                        var clip = new AnimationClipAsset
                        {
                            duration = 1000f,
                            tracks = [new AnimationTrack("probe.sample", [key])]
                        };
                        Animation.Pause(Animation.Play(clip, new AnimationTarget(identity)));
                        started = true;
                    }
                }

                [AnimationBindingProviderAttribute("probe", "probe.sample", AnimationValueKind.Scalar)]
                public sealed class SampleBinding : AnimationBindingProvider
                {
                    public override bool TryApply(AnimationTarget target, AnimationValue value)
                    {
                        if (target.Resolve<Probe>() is not { started: true } probe) return false;

                        probe.sample = (int)value.x * {{multiplier}};
                        return true;
                    }
                }
                """);
    }

    private static EditorHostOptions CreateOptions(string project)
        => new()
    {
        projectDirectory = project,
        dotnetHost = ScriptExecutionTestHost.CreateLaunch().FileName,
        keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
        createEngineHost = ScriptExecutionTestHost.CreateHost,
        deferReloadsToFrameBoundary = true,
        composeServices = owner =>
        [
            owner.resources.Own(
                new ScriptAuthoringSession(
                    owner.project.projectDirectory,
                    typeof(ScriptExecutionTestHost).Assembly.Location,
                    owner.workerBudget
                )
            )
        ],
        executionWorker = new EditorExecutionWorkerLaunch(
            ScriptExecutionTestHost.buildID,
            directory => ScriptExecutionTestHost.CreateLaunch("--load-closure", directory)
        )
    };
}
