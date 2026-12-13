using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Modules.DotNet;
using Inno.Animation;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Execution;
using Inno.Core.Input;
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

public sealed class EditorPlayExecutionTests
{
    [Fact]
    public void PlayActionsKeepTheCurrentGameAcrossCompilerFailureAndRepair()
    {
        string project = Directory.CreateTempSubdirectory("InnoLivePlay").FullName;
        string trace = Path.Combine(project, "counter.txt");
        string script = Path.Combine(Directory.CreateDirectory(Path.Combine(project, "Assets")).FullName, "Counter.cs");
        try
        {
            string editor = Directory.CreateDirectory(Path.Combine(project, "Assets", "Editor")).FullName;
            File.WriteAllText(Path.Combine(editor, "Initializer.editor.cs"), """
                using System;
                using InnoEditor.PlayMode;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;

                [StableTypeID("273cd179-c3a8-4490-9231-f863d623d6fa")]
                public sealed class PreviewInitializer : EditorPreviewInitializer
                {
                    protected override void Initialize(GameScene scene, ReadOnlyMemory<byte> initialState)
                    {
                        if (initialState.IsEmpty)
                        {
                            throw new FormatException("Expected a preview label.");
                        }
                        scene.name = $"{Environment.ProcessId}/{initialState.Span[0]}";
                    }
                }
                """);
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
            string? previewViewport = null;
            var previews = new EditorPreviewOptions
            {
                execution = loop.execution,
                inputs = routing,
                createSubsystems = (
                    session,
                    lifetime,
                    viewportID
                ) =>
                {
                    EventInputSource source = lifetime.Own(new EventInputSource(0));
                    lifetime.Own(
                        routing.Register(viewportID, source.ProcessEvent, () => source.textInputRequest, () => source.connectedGamepads)
                    );
                    previewViewport = viewportID;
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
            long viewportGeneration = 0;
            Compile(ScriptCompilationTicketState.Succeeded);
            AssetPath inputPath = AssetPath.Project("Controls.iasset");
            var profile = new InputActionProfile
            {
                maps =
                [
                    new InputActionMap
                    {
                        id = "gameplay",
                        actions =
                        [
                            new InputActionDefinition
                            {
                                id = "confirm",
                                bindings =
                                [
                                    new InputActionBinding
                                    {
                                        id = "primary",
                                        deviceID = InputActionBinding.KEYBOARD_ID,
                                        controlID = nameof(KeyCode.A)
                                    },
                                    new InputActionBinding
                                    {
                                        id = "secondary",
                                        deviceID = InputActionBinding.KEYBOARD_ID,
                                        controlID = nameof(KeyCode.K)
                                    }
                                ]
                            }
                        ]
                    }
                ]
            };
            Assert.True(product.project.assets.Save(inputPath, profile));
            product.project.settings.SetProjectOverride(
                InputProjectSettings.settingID,
                new InputProjectSettings { profile = product.project.assets.Load<InputActionProfile>(inputPath) },
                []
            );
            IEditorLiveCompilation live = Assert.IsAssignableFrom<IEditorLiveCompilation>(scripting);
            PumpUntil(() => live.authoringCompilation is not null);
            using (var candidate = new ScriptExecutionSession(product.project, product.execution!))
            {
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
                candidate.Prepare(live.authoringCompilation!, new ScriptExecutionSceneSet(null, []));
                Assert.True(SpinWait.SpinUntil(candidate.TryPublish, TimeSpan.FromSeconds(30)));
                IDisposable previous = live.BindExecution(candidate);
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
                previous.Dispose();
                using IDisposable replacement = live.BindExecution(candidate);
                previous.Dispose();
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
            }
            GameScene scene = product.scenes.LoadNewSceneAdditive();
            Assert.True(actions.TryGetModule(out SceneEdits? edits));
            GameObject owner = edits!.CreateGameObject(scene);
            EditorActionResult added = actions.Execute(
                actions.CreateRequest(
                    SceneActionIDs.ADD_COMPONENT,
                    new TypeRef(new Guid("bb636cb1-0401-43ec-8772-a8b86948667e")),
                    new[] { EditorObjectReference.Capture(owner) }
                )
            );
            Assert.True(added.succeeded, added.message);
            EditorObjectReference editCounter = Assert.Single(added.objects);
            WriteScript("invalid +");
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Failed);
            VerifyPreviewActions();
            WriteScript("1");
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Ready);
            var speed = new AnimationParameter { isFloat = true, name = "Speed", defaultFloat = 2f };
            var running = new AnimationParameter { name = "Running" };
            var idle = new AnimationState();
            var run = new AnimationState { speed = 2f };
            var blend = new AnimationTransition { from = idle.id, to = run.id, durationSeconds = 1000f };
            AssetPath path = AssetPath.Project("Movement.ianimation");
            var controller = new AnimationAsset
            {
                parameters = [speed, running],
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
            PumpUntil(() => runtime.context.statistics.GetSnapshot().Any(
                item => item.id.value == "inno.jobs.workers.Execution" && item.value.StartsWith("1/2", StringComparison.Ordinal)
            ));
            IReadOnlyList<EditorStatistic> statistics = runtime.context.statistics.GetSnapshot();
            Assert.Contains(statistics, static value => value.id.value == "inno.jobs.compute.Frame");
            Assert.Contains(statistics, static value => value.id.value == "inno.jobs.workers.Authoring");
            ScriptExecutionIdentity first = world!.active!.Value;
            string activeDirectory = scripting!.lastCompilation!.outputDirectory!;
            string cache = Path.GetDirectoryName(activeDirectory)!;
            string expired = Directory.CreateDirectory(Path.Combine(cache, new string('a', 64))).FullName;
            DateTime old = DateTime.UtcNow.AddDays(-8);
            Directory.SetLastWriteTimeUtc(activeDirectory, old);
            Directory.SetLastWriteTimeUtc(expired, old);
            Assert.Equal(scene.identity.persistentID, Assert.Single(State().scenes).persistentID);
            Execute("pause");
            Assert.True(actions.TryGetModule(out SceneQueries? playQueries));
            EditorObjectReference playing = Assert.Single(State().scenes);
            Assert.NotEqual(EditorObjectReference.Capture(scene), playing);
            EditorObjectReference player = Assert.Single(playQueries!.GetObjects(playing)).reference;
            EditorObjectReference counter = playQueries.GetComponents(player)
                .Single(item => item.reference.persistentID == editCounter.persistentID)
                .reference;
            Guid target = counter.persistentID;
            using EditorActionClient client = actions.CreateClient();
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 1, 640, 360);
            Assert.True(Inject(EditorRuntimeInputKind.FocusAcquire, 1).succeeded);
            Assert.True(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            Execute("step");
            Assert.Equal("1", File.ReadAllText(trace));
            Assert.Equal("True", File.ReadAllText(trace + ".pressed"));
            Assert.Equal("True", File.ReadAllText(trace + ".action"));
            Assert.Contains(KeyCode.A, loop.inputSnapshot.keysPressed);
            EditorQueryResult monitored = actions.CaptureQuery(new EditorQueryRequest("input/monitor"));
            EditorInputMonitor reading = Assert.IsType<EditorInputMonitor>(monitored.value);
            Assert.Contains(KeyCode.A, reading.keysPressed);
            Assert.Empty(reading.actions);
            SceneObjectSnapshot spawned = Assert.Single(playQueries.GetObjects(playing), item => item.name == "Runtime");
            Assert.Single(playQueries.GetComponents(spawned.reference));
            Assert.Equal(spawned.reference, playQueries.GetObjects(playing).Single(item => item.reference == player).parent);
            SceneObjectSnapshot extra = Assert.Single(playQueries.GetScenes(), item => item.name == "Extra");
            Assert.Equal(extra.reference.persistentID, world.ReadState().activeSceneID);
            Assert.Contains(extra.reference, State().scenes);
            Assert.Equal("1", playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json);
            Execute("step");
            Assert.Equal("False", File.ReadAllText(trace + ".pressed"));
            Assert.Equal("False", File.ReadAllText(trace + ".action"));
            Assert.Equal(first, world.active);
            Assert.Equal(2, State().frameCount);
            Assert.Contains(playQueries.GetObjects(playing), item => item.reference == spawned.reference);
            Assert.Single(world.ReadState().sceneIDs);
            Assert.Null(world.ReadProperty(target, "checkpoint"));
            Assert.Equal("2", world.ReadProperty(target, "count"));
            Execute("step");
            Assert.Equal(playing, Assert.Single(playQueries.GetScenes()).reference);
            Assert.Throws<ArgumentException>(() => playQueries.GetObjects(extra.reference));
            SceneObjectSnapshot survivor = Assert.Single(playQueries.GetObjects(playing));
            Assert.Equal(player, survivor.reference);
            Assert.Equal(playing, survivor.parent);
            Assert.Throws<ArgumentException>(() => playQueries.GetComponents(spawned.reference));
            Assert.Equal("3", playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json);
            Execute("step");
            EditorObjectReference marker = Assert.Single(
                playQueries.GetComponents(player),
                item => item.typeID == new Guid("33da2da8-c0be-4660-aa50-947b19e4d6ea")
            ).reference;
            Execute("step");
            EditorObjectReference system = Assert.Single(playQueries.GetSystems(playing)).reference;
            Assert.Equal("4", playQueries.GetProperties(marker).Single(row => row.inspection.name == "created").json);
            Execute("step");
            Assert.Throws<ArgumentException>(() => playQueries.GetProperties(marker));
            Assert.Equal(system, Assert.Single(playQueries.GetSystems(playing)).reference);
            Execute("step");
            Assert.Throws<ArgumentException>(() => playQueries.GetProperties(system));
            Assert.Empty(playQueries.GetSystems(playing));
            Assert.Equal("7", playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json);
            Assert.Equal(first, world.active);
            Execute("resume");
            long startFrame = loop.acknowledgedFrame;
            // Block the Editor update loop while the worker drives the simulation.
            Thread.Sleep(250);
            Execute("pause");
            long stopped = State().acknowledgedFrame;
            Assert.True(stopped > startFrame);
            Assert.Equal(stopped, loop.acknowledgedFrame);
            EditorActionResult stepped = actions.Execute(
                actions.CreateRequest("play-mode/step", new EditorFrameStep { frames = 4 }, [])
            );
            Assert.True(stepped.succeeded, stepped.message);
            Assert.Equal(stopped + 4, State().acknowledgedFrame);
            Assert.Equal(stopped + 4, loop.acknowledgedFrame);
            Execute("resume");
            EditorModalExtension compilationModal = runtime.modals.Single(modal => modal.id == "scripting.compilation");
            Assert.Equal("Compiling Scripts", compilationModal.title);
            Assert.False(compilationModal.TryGetProgress(out _));
            WriteScript("invalid +");
            PumpUntil(() => compilationModal.TryGetProgress(out _) || scripting!.state == EditorScriptCompilationState.Failed);
            Assert.True(compilationModal.TryGetProgress(out _));
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Failed);
            Assert.False(compilationModal.TryGetProgress(out _));
            Assert.Equal(first, world.active);
            Assert.False(Directory.Exists(expired));
            Assert.True(Directory.Exists(activeDirectory));
            Execute("pause");
            long before = State().frameCount;
            Assert.True(before > 1);
            Assert.Equal(before.ToString(), File.ReadAllText(trace));
            Execute("resume");
            string gate = Path.Combine(project, "Library", "IDE", "References", "projection.lock");
            string solution = Path.Combine(project, "InnoProject.sln");
            IScriptCompilationTicket queued;
            long inheritedFrames;
            using (FileStream projection = File.Open(gate, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                File.Delete(solution);
                WriteScript("10");
                PumpUntil(() => compilationModal.TryGetProgress(out _) || world.active != first);
                Assert.True(compilationModal.TryGetProgress(out _));
                PumpUntil(() => world.active != first);
                Assert.False(compilationModal.TryGetProgress(out _));
                Assert.Equal(world.active!.Value.generation, viewportGeneration);
                inheritedFrames = world.acknowledgedFrame;
                Execute("pause");
                Assert.False(File.Exists(solution));
                Assert.Equal(EditorScriptCompilationState.Compiling, scripting!.state);
                queued = scripting.RequestCompilation();
                PumpUntil(() => queued.state == ScriptCompilationTicketState.Compiling);
                Assert.True(compilationModal.TryGetProgress(out _));
            }
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Ready);
            Assert.False(compilationModal.TryGetProgress(out _));
            Assert.Equal(ScriptCompilationTicketState.Succeeded, queued.state);
            Assert.True(File.Exists(solution));
            Assert.True(Directory.Exists(activeDirectory));
            Assert.Equal(first.sessionID, world.active!.Value.sessionID);
            Assert.True(world.active.Value.generation > first.generation);
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 2, 640, 360);
            Assert.False(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            long reloadedFrame = State().frameCount;
            Assert.True(reloadedFrame > before);
            Assert.InRange(inheritedFrames, before, reloadedFrame);
            // Publication resumes the detached clock. Each frame before Pause uses the new increment.
            long continued = inheritedFrames + (reloadedFrame - inheritedFrames) * 10;
            Assert.Equal(continued.ToString(), world.ReadProperty(target, "count"));
            Execute("step");
            Assert.Equal((continued + 10).ToString(), File.ReadAllText(trace));
            Assert.Equal(reloadedFrame + 1, State().frameCount);
            Assert.Null(world.ReadProperty(target, "missing"));
            Assert.Equal((continued + 10).ToString(), world.ReadProperty(target, "count"));
            EditorActionResult until = actions.Execute(
                actions.CreateRequest(
                    "runtime/run-until",
                    new EditorRunUntil { property = "count", value = (continued + 30).ToString(), maxFrames = 3 },
                    new[] { counter }
                )
            );
            Assert.True(until.succeeded, until.message);
            Assert.Equal(reloadedFrame + 3, State().frameCount);
            Assert.Equal((continued + 30).ToString(), File.ReadAllText(trace));
            ScriptExecutionIdentity published = world.active.Value;
            File.Delete(solution);
            Directory.CreateDirectory(solution);
            IScriptCompilationTicket request = scripting!.RequestCompilation();
            PumpUntil(() => request.isCompleted);
            Assert.Equal(ScriptCompilationTicketState.Succeeded, request.state);
            Assert.Contains("IDE project generation failed", request.status, StringComparison.Ordinal);
            Assert.Equal(published, world.active);
            Execute("step");
            Assert.Equal((continued + 40).ToString(), File.ReadAllText(trace));
            Directory.Delete(solution);
            Compile(ScriptCompilationTicketState.Succeeded);
            Assert.True(File.Exists(solution));
            Assert.Equal(published, world.active);
            ScenePropertySnapshot current = playQueries.GetProperties(counter).Single(row => row.inspection.name == "count");
            Assert.Equal((continued + 40).ToString(), current.json);
            Assert.False(edits.CanEdit(owner));
            object? compilation = scripting.lastCompilation;
            SetParameter(speed with { defaultFloat = 7f });
            SetParameter(running with { defaultBool = true });
            AnimationControllerStatus playback = ReadAnimator(7f, true);
            Assert.Equal(blend.id, playback.transition);
            Assert.True(playback.transitionProgress > 0f);
            Assert.True(actions.history.Undo().succeeded);
            Assert.Equal(playback, ReadAnimator(7f, false));
            Assert.True(actions.history.Undo().succeeded);
            Assert.Equal(playback, ReadAnimator(2f, false));
            Assert.True(actions.history.Redo().succeeded);
            Assert.True(actions.history.Redo().succeeded);
            EditorActionResult updated = actions.Execute(
                actions.CreateRequest(
                    SceneActionIDs.SET_PROPERTY,
                    new ScenePropertyAssignment { property = "count", valueContract = current.contracts[0].contract, json = "500" },
                    [counter]
                )
            );
            Assert.True(updated.succeeded, updated.message);
            Assert.Equal("500", world.ReadProperty(target, "count"));
            EditorHistoryResult undo = actions.history.Undo();
            Assert.True(undo.succeeded, undo.message);
            Assert.Equal((continued + 40).ToString(), world.ReadProperty(target, "count"));
            EditorHistoryResult redo = actions.history.Redo();
            Assert.True(redo.succeeded, redo.message);
            Assert.Equal("500", world.ReadProperty(target, "count"));
            Execute("step");
            Assert.Equal("510", File.ReadAllText(trace));
            Assert.Equal("510", playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json);
            Assert.Equal(published, world.active);
            Assert.Same(compilation, scripting.lastCompilation);
            playback = ReadAnimator(7f, true);
            long pausedFrame = State().frameCount;
            WriteScript("invalid +");
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Failed);
            Assert.Equal(published, world.active);
            Assert.Equal(pausedFrame, State().frameCount);
            Assert.Equal(playback, ReadAnimator(7f, true));
            WriteScript("20");
            PumpUntil(() => world.isPreparing);
            Assert.True(actions.history.Undo().succeeded);
            Assert.True(actions.history.Redo().succeeded);
            SetParameter(speed with { defaultFloat = 9f });
            Assert.Equal("500", world.ReadProperty(target, "count"));
            PumpUntil(() => world.active != published);
            Assert.Equal(pausedFrame, State().frameCount);
            Assert.Equal(playback, ReadAnimator(9f, true));
            Assert.Equal("500", world.ReadProperty(target, "count"));
            Execute("step");
            Assert.Equal("520", File.ReadAllText(trace));
            AnimationControllerStatus advanced = ReadAnimator(9f, true);
            Assert.True(advanced.transitionProgress > playback.transitionProgress);
            Assert.True(actions.history.Undo().succeeded);
            Assert.Equal(advanced, ReadAnimator(7f, true));
            Assert.True(actions.history.Redo().succeeded);
            Assert.Equal(advanced, ReadAnimator(9f, true));
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Ready);
            Execute("exit");
            PumpUntil(() => State().state == EditorPlayModeState.Editing);
            Assert.Null(world.active);
            Assert.True(edits.CanEdit(owner));
            Assert.Same(owner, Assert.Single(scene.GetObjects()));
            Assert.Null(owner.transform.parent);
            Assert.Equal("0", playQueries.GetProperties(editCounter).Single(row => row.inspection.name == "count").json);

            Assert.Equal(default, animator.playbackStatus);
            Assert.True(animator.TryGetFloat(speed.id, out float authored));
            Assert.Equal(2f, authored);

            AnimationControllerStatus ReadAnimator(
                float expectedSpeed,
                bool expectedRunning
            ) {
                PropertyAnimator live = Assert.IsType<PropertyAnimator>(edits.AccessPlayComponent(animatorID));
                Assert.True(live.TryGetFloat(speed.id, out float actual));
                Assert.Equal(expectedSpeed, actual);
                Assert.True(live.TryGetBool(running.id, out bool flag));
                Assert.Equal(expectedRunning, flag);
                return live.playbackStatus;
            }

            void SetParameter(AnimationParameter parameter)
            {
                GameComponent live = Assert.IsType<PropertyAnimator>(edits.AccessPlayComponent(animatorID));
                EditorActionResult change = actions.Execute(
                    actions.CreateRequest("animation/set-playback-parameter", parameter, [EditorObjectReference.Capture(live)])
                );
                Assert.True(change.succeeded, change.message);
            }

            void VerifyPreviewActions()
            {
                using EditorActionClient previewClient = actions.CreateClient();
                var initializer = new Guid("273cd179-c3a8-4490-9231-f863d623d6fa");
                EditorActionResult opened = previewClient.Execute(
                    actions.CreateRequest(
                        EditorPreviewActionIDs.START,
                        new EditorPreviewStart { paused = true, randomSeed = 123, initializer = initializer, initialState = [42] },
                        [EditorObjectReference.Capture(scene)]
                    )
                );
                Assert.NotNull(opened.completion);
                PumpUntil(() => opened.completion.IsCompleted);
                opened = opened.completion.GetAwaiter().GetResult();
                Assert.True(opened.succeeded, opened.message);
                EditorObjectReference isolated = Assert.Single(opened.objects);
                string endpointID = Assert.IsType<string>(previewViewport);
                Assert.True(actions.TryGetModule(out IEditorPreviewSessions? sessions));
                Assert.Equal(123, Assert.Single(sessions!.Capture()).randomSeed);
                string label = Assert.Single(sessions.Capture()).name;
                Assert.EndsWith("/42", label, StringComparison.Ordinal);
                Assert.NotEqual($"{Environment.ProcessId}/42", label);
                EditorActionResult rejected = previewClient.Execute(
                    actions.CreateRequest(
                        EditorPreviewActionIDs.START,
                        new EditorPreviewStart { initializer = initializer },
                        [EditorObjectReference.Capture(scene)]
                    )
                );
                Assert.NotNull(rejected.completion);
                PumpUntil(() => rejected.completion.IsCompleted);
                Assert.False(rejected.completion.GetAwaiter().GetResult().succeeded);
                Assert.Equal(label, Assert.Single(sessions.Capture()).name);
                Assert.True(actions.TryGetModule(out SceneQueries? queries));
                EditorObjectReference copy = Assert.Single(queries!.GetObjects(isolated)).reference;
                Guid id = editCounter.persistentID;
                EditorObjectReference component = queries.GetComponents(copy).Single(item => item.reference.persistentID == id).reference;
                Assert.NotEqual(editCounter, component);
                routing.ReportOutput(endpointID, 1, 640, 360);
                Assert.True(InjectPreview(EditorRuntimeInputKind.FocusAcquire).succeeded);
                Assert.True(InjectPreview(EditorRuntimeInputKind.KeyDown).succeeded);
                EditorActionResult step = previewClient.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [isolated]));
                Assert.True(step.succeeded, step.message);
                Assert.Equal("1", File.ReadAllText(trace));
                Assert.Equal("True", File.ReadAllText(trace + ".action"));
                Assert.True(InjectPreview(EditorRuntimeInputKind.FocusRelease).succeeded);
                Assert.Equal(0, world!.ReadState().frameCount);
                EditorActionResult until = previewClient.Execute(
                    actions.CreateRequest(
                        "runtime/run-until",
                        new EditorRunUntil { property = "count", value = "3", maxFrames = 2 },
                        [component]
                    )
                );
                Assert.True(until.succeeded, until.message);
                Assert.Equal("3", File.ReadAllText(trace));
                Assert.Equal("1", File.ReadAllText(trace + ".release-count"));
                Assert.Equal("3", queries.GetProperties(component).Single(property => property.inspection.name == "count").json);
                IReadOnlyList<ScenePropertySnapshot> source = queries.GetProperties(editCounter);
                Assert.Equal("0", source.Single(property => property.inspection.name == "count").json);
                using EditorActionClient sibling = actions.CreateClient();
                EditorActionResult pending = sibling.Execute(
                    actions.CreateRequest(
                        EditorPreviewActionIDs.START,
                        new EditorPreviewStart { paused = true },
                        [EditorObjectReference.Capture(scene)]
                    )
                );
                Assert.NotNull(pending.completion);
                PumpUntil(() => pending.completion.IsCompleted);
                EditorActionResult second = pending.completion.GetAwaiter().GetResult();
                Assert.True(second.succeeded, second.message);
                Guid secondID = sessions.Capture().Single(item => item.clientID == sibling.id).id;
                string viewport = "inno.editor.preview." + secondID.ToString("N");
                routing.ReportOutput(viewport, 1, 640, 360);
                EditorRuntimeInputKind[] commands = [EditorRuntimeInputKind.FocusAcquire, EditorRuntimeInputKind.KeyDown];
                foreach (EditorRuntimeInputKind kind in commands)
                {
                    EditorActionResult delivered = sibling.Execute(
                        actions.CreateRequest(
                            "runtime/input",
                            new EditorRuntimeInput { kind = kind, key = KeyCode.B, outputGeneration = 1 },
                            second.objects
                        )
                    );
                    Assert.True(delivered.succeeded, delivered.message);
                }
                Assert.True(sibling.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, second.objects)).succeeded);
                Assert.Equal("11", File.ReadAllText(trace));
                Assert.True(previewClient.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [isolated])).succeeded);
                Assert.Equal("4", File.ReadAllText(trace));
                Assert.True(previewClient.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, [isolated])).succeeded);
                Assert.True(sibling.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, second.objects)).succeeded);
                Assert.Equal("22", File.ReadAllText(trace));
                Assert.True(sibling.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, second.objects)).succeeded);
                Assert.False(routing.Contains(viewport));
                Assert.Null(world.active);
                Assert.Empty(sessions.Capture());

                EditorActionResult InjectPreview(EditorRuntimeInputKind kind)
                    => previewClient.Execute(
                        actions.CreateRequest(
                            "runtime/input",
                            new EditorRuntimeInput { kind = kind, key = KeyCode.K, outputGeneration = 1 },
                            [isolated]
                        )
                    );
            }

            EditorActionResult Inject(
                EditorRuntimeInputKind kind,
                ulong generation
            ) => client.Execute(
                actions.CreateRequest(
                    "runtime/input",
                    new EditorRuntimeInput { kind = kind, key = KeyCode.A, outputGeneration = generation },
                    State().scenes
                )
            );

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
                    // The interactive host presents the Game viewport before draining end-of-frame work.
                    viewportGeneration = loop.generation;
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

        void WriteScript(string increment)
        {
            string path = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(trace, quote: true);
            File.WriteAllText(script, $$"""
                using InnoEngine.Input;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                using InnoEngine.Serialization;

                [StableTypeID("33da2da8-c0be-4660-aa50-947b19e4d6ea")]
                public sealed class Marker : GameBehavior
                {
                    [SerializableProperty]
                    public int created { get; set; }
                }

                [StableTypeID("241d3df7-3690-4c11-8a47-77c090cc5084")]
                public sealed class TemporarySystem : GameSystem { }

                [StableTypeID("bb636cb1-0401-43ec-8772-a8b86948667e")]
                public sealed class Counter : GameBehavior
                {
                    private int m_releaseCount;
                    [SerializableProperty]
                    public int count { get; set; }

                    private bool rejectCapture;

                    [SerializableProperty]
                    public int checkpoint
                    {
                        get => rejectCapture ? throw new System.FormatException("Busy") : 0;
                        set { }
                    }

                    protected override void Update()
                    {
                        rejectCapture = false;
                        count += {{increment}};
                        if (Input.snapshot.IsKeyDown(KeyCode.B))
                        {
                            count += 10;
                        }
                        if (Input.snapshot.WasKeyPressed(KeyCode.A))
                        {
                            gameObject.transform.SetParent(gameObject.scene.CreateObject("Runtime").transform);
                            SceneManager.LoadNewSceneAdditive("Extra");
                        }
                        else if (gameObject.scene.FindObject("Runtime") is { } spawned)
                        {
                            gameObject.transform.SetParent(null);
                            gameObject.scene.DestroyObject(spawned);
                            SceneManager.UnloadActiveScene();
                            rejectCapture = true;
                        }
                        else if (count == 4)
                        {
                            gameObject.AddComponent<Marker>().created = count;
                        }
                        else if (count == 5)
                        {
                            gameObject.scene.AddSystem<TemporarySystem>();
                        }
                        else if (count == 6)
                        {
                            gameObject.RemoveComponent(gameObject.GetComponent<Marker>());
                        }
                        else if (count == 7)
                        {
                            gameObject.scene.RemoveSystem(gameObject.scene.GetSystems()[0]);
                        }
                        System.IO.File.WriteAllText({{path}} + ".pressed", Input.snapshot.WasKeyPressed(KeyCode.A).ToString());
                        InputActionState confirm = Input.actions.actions["confirm"];
                        System.IO.File.WriteAllText({{path}} + ".action", confirm.pressed.ToString());
                        if (confirm.released)
                        {
                            m_releaseCount++;
                        }
                        System.IO.File.WriteAllText({{path}} + ".release-count", m_releaseCount.ToString());
                        System.IO.File.WriteAllText({{path}}, count.ToString());
                    }
                }
                """);
        }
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
