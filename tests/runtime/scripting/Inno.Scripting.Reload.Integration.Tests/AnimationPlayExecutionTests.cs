using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

[Collection(nameof(ScriptProcessCollection))]
public sealed class AnimationPlayExecutionTests
{
    [Fact]
    public void PausedWorkerRebindsClipAndRetiresAnimationHistoryOnReload()
    {
        string project = Directory.CreateTempSubdirectory("InnoAnimationPlay").FullName;
        string script = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName, "Probe.cs");
        try
        {
            WriteScript("1");
            using var resources = new LifetimeScope();
            using EditorProductSession product = EditorProductSession.Open(CreateOptions(project), resources);
            using IDisposable scope = product.EnterExecutionScope();
            var inputContext = new InputExecutionContext();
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
                    input = inputContext,
                    inputBackend = new InputBackend(input.CreateBackend),
                    encodeInput = new EditorExecutionInput().Encode,
                    releaseOutput = static () => {}
                }
            };
            var previews = new EditorPreviewOptions
            {
                execution = loop.execution,
                inputs = routing,
                openInput = (
                    _,
                    lifetime
                ) =>
                {
                    EventInputSource source = lifetime.Own(new EventInputSource(0));
                    return new InputBackend(source.CreateBackend);
                },
                createServices = (
                    _,
                    backend
                ) => [
                    RuntimeModuleFactory.For<InputModule>(),
                    inputContext,
                    Assert.IsType<InputBackend>(backend)
                ]
            };
            var options = new RuntimeSessionOptions { kind = RuntimeSessionKind.Play, applicationID = "inno.editor.play" };
            using EditorInteractionRuntime runtime = product.CreateInteractionRuntime(
                [
                    loop,
                    input,
                    routing,
                    audio,
                    options,
                    previews
                ],
                [
                    "scene-workspace", "scene-queries", "scene-edits",
                    "editor-scripting", "scripting.csharp-text-language",
                    "play-mode", "preview-sessions",
                    "animation.documents"
                ]
            );
            runtime.Start();
            IEditorInteractionHost actions = runtime.interactions;
            Assert.True(actions.TryGetModule(out IEditorScriptCompilation? scripting));
            float elapsed = 0;
            Compile(ScriptCompilationTicketState.Succeeded);
            GameScene scene = product.scenes.LoadNewSceneAdditive();
            Assert.True(actions.TryGetModule(out SceneEdits? edits));
            Assert.True(actions.TryGetModule(out SceneQueries? queries));
            Assert.True(actions.TryGetModule(out AnimationDocuments? animation));
            using ScenePropertyProjectionInterest animationInterest = queries!.TrackPropertyProjection();
            EditorActionResult created = actions.Execute(
                new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)])
            );
            Assert.True(created.succeeded, created.message);
            GameObject owner = Assert.IsType<GameObject>(product.identities.Get<GameObject>(Assert.Single(created.objects).persistentID));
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
            PropertyAnimator animator = owner.AddComponent<PropertyAnimator>();
            animator.controller = product.project.assets.Load<AnimationAsset>(path);
            Guid animatorID = animator.identity.persistentID;
            Execute("enter");
            PumpUntil(() => State().state == EditorPlayModeState.Playing);
            Execute("pause");
            Execute("step");
            Execute("step");
            ScriptExecutionIdentity first = world!.active!.Value;
            long paused = State().frameCount;
            Assert.Equal("7", world.ReadProperty(probe, "sample"));
            AnimationPlaybackView initial = ReadAnimator(2f);
            AnimationControllerStatus status = initial.status;
            Assert.NotEqual(Guid.Empty, status.playbackID);
            Assert.Equal(blend.id, status.transition);
            Assert.True(status.transitionProgress > 0f);
            AnimationPlaybackParameterEdit edit = Assert.IsType<AnimationPlaybackParameterEdit>(
                initial.CreateEdit(speed with { defaultFloat = 9f })
            );
            EditorActionRequest request = actions.CreateRequest(
                "animation/set-playback-parameter",
                edit,
                [initial.reference]
            );
            EditorActionResult change = FinishAction(request);
            Assert.True(change.succeeded, change.message);

            WriteScript("invalid +");
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Failed);
            Assert.Equal(first, world.active);
            Assert.Equal(status, ReadAnimator(9f).status);
            WriteScript("2");
            PumpUntil(() => world.isPreparing);
            PumpUntil(() => world.active != first && scripting!.state == EditorScriptCompilationState.Ready);
            Assert.Equal(paused, State().frameCount);
            Assert.Equal(status, ReadAnimator(9f).status);
            Assert.False(FinishAction(request).succeeded);
            Assert.False(FinishAction(new EditorActionRequest("editor/undo")).succeeded);

            Execute("step");
            // The repaired binding doubles the frozen key. A restarted clip would also double the key itself.
            Assert.Equal("14", world.ReadProperty(probe, "sample"));
            PumpUntil(() => ReadPlayback()?.status.transitionProgress > status.transitionProgress);
            Execute("exit");
            PumpUntil(() => State().state == EditorPlayModeState.Editing);

            EditorActionResult FinishAction(EditorActionRequest action)
            {
                EditorActionResult result = actions.Execute(action);
                if (result.completion is not { } completion)
                {
                    return result;
                }
                PumpUntil(() => completion.IsCompleted);
                return completion.GetAwaiter().GetResult();
            }

            AnimationPlaybackView ReadAnimator(float expected)
            {
                AnimationPlaybackView? view = null;
                PumpUntil(() => (
                    (view = ReadPlayback()) is not null
                    && view.TryGetFloat(speed.id, out float actual) && actual == expected
                ));
                return view!;
            }

            AnimationPlaybackView? ReadPlayback()
            {
                SceneObjectSnapshot? projected = queries!.GetScenes()
                    .SelectMany(row => queries.GetObjects(row.reference))
                    .Where(row => row.reference.persistentID == owner.identity.persistentID)
                    .SelectMany(row => queries.GetComponents(row.reference))
                    .SingleOrDefault(row => row.reference.persistentID == animatorID);
                animationInterest.SetTargets(projected is null ? [] : [projected.reference]);
                return projected is null ? null : animation!.GetPlayback(
                    queries,
                    projected.reference,
                    animator.controller!.identity.persistentID
                );
            }

            void Compile(ScriptCompilationTicketState expected)
            {
                IScriptCompilationTicket ticket = scripting!.RequestCompilation();
                PumpUntil(() => ticket.isCompleted);
                Assert.True(ticket.state == expected, ticket.status + string.Join("; ", ticket.result?.diagnostics ?? []));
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
        createEngineHost = static () =>
        {
            EngineHost engine = ScriptExecutionTestHost.CreateHost();
            return engine;
        },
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
