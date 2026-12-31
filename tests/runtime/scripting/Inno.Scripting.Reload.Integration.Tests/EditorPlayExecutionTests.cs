using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Modules.DotNet;
using Inno.Animation;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Core.Settings;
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
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload.Integration.Tests;

[Collection(nameof(ScriptProcessCollection))]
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
            AssetPath textPath = AssetPath.Project("Counter.txt");
            File.WriteAllText(Path.Combine(project, "Assets", textPath.localPath), "Counter");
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
            product.project.settings.SetProjectOverride(
                ProjectIdentitySettings.settingID,
                new ProjectIdentitySettings { projectId = "play-settings-probe" },
                []
            );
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
                    inputBackend = new InputBackend(input.CreateBackend),
                    encodeInput = new EditorExecutionInput().Encode,
                    releaseOutput = static () => {}
                }
            };
            string? previewViewport = null;
            var previews = new EditorPreviewOptions
            {
                execution = loop.execution,
                inputs = routing,
                openInput = (
                    viewportID,
                    lifetime
                ) =>
                {
                    EventInputSource source = lifetime.Own(new EventInputSource(0));
                    lifetime.Own(
                        routing.Register(viewportID, source.ProcessEvent, () => source.textInputRequest, () => source.connectedGamepads)
                    );
                    previewViewport = viewportID;
                    return new InputBackend(source.CreateBackend);
                },
                createServices = (
                    _,
                    backend
                ) => [
                    RuntimeModuleFactory.For<InputModule>(),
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
            long viewportGeneration = 0;
            Compile(ScriptCompilationTicketState.Succeeded);
            InputActionProfile resolved = Assert.IsType<InputActionProfile>(
                product.project.settings.Get<InputProjectSettings>(InputProjectSettings.settingID).profile
            );
            Assert.False(resolved.isMissing);
            Assert.Equal(product.project.assets.Load<InputActionProfile>(inputPath)!.identity.persistentID, resolved.identity.persistentID);
            IEditorLiveCompilation live = Assert.IsAssignableFrom<IEditorLiveCompilation>(scripting);
            PumpUntil(() => live.authoringCompilation is not null);
            using (var candidate = new ScriptExecutionSession(product.project, product.execution!))
            {
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
                candidate.Prepare(live.authoringCompilation!, new ScriptExecutionSceneSet(null, []));
                Assert.True(SpinWait.SpinUntil(() => candidate.AdvancePublication().IsPublished(), TimeSpan.FromSeconds(30)));
                IDisposable previous = live.BindExecution(candidate);
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
                previous.Dispose();
                using IDisposable replacement = live.BindExecution(candidate);
                previous.Dispose();
                Assert.Throws<InvalidOperationException>(() => live.BindExecution(candidate));
            }
            GameScene scene = product.scenes.LoadNewSceneAdditive();
            Assert.True(actions.TryGetModule(out SceneEdits? edits));
            EditorActionResult created = actions.Execute(
                new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)])
            );
            Assert.True(created.succeeded, created.message);
            GameObject owner = Assert.IsType<GameObject>(product.identities.Get<GameObject>(Assert.Single(created.objects).persistentID));
            owner.transform.localPosition = new Vector3(2, 0, 0);
            string authoredName = owner.name;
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
            const string INITIAL_RANGE = """{"min":10,"max":20}""";
            const string CHANGED_RANGE = """{"min":15,"max":20}""";
            Assert.True(actions.TryGetModule(out SceneQueries? editQueries));
            Assert.True(Finish(actions.Execute(PropertyEdit(ReadEditField("maximumDamage"), "30"))).succeeded);
            ScenePropertySnapshot editDamage = ReadEditField("damage");
            Assert.Equal(INITIAL_RANGE, editDamage.json);
            Assert.True(editDamage.canWrite);
            Assert.False(Finish(actions.Execute(PropertyEdit(editDamage, """{"min":30,"max":20}"""))).succeeded);
            const string EXTENDED_RANGE = """{"min":15,"max":25}""";
            EditorActionRequest incompatible = actions.CreateRequest(
                SceneActionIDs.SET_PROPERTIES,
                new ScenePropertyAssignments
                {
                    assignments = [Assign(editDamage, EXTENDED_RANGE), Assign(ReadEditField("maximumDamage"), "20")]
                },
                [editCounter]
            );
            Assert.False(Finish(actions.Execute(incompatible)).succeeded);
            Assert.Equal("30", ReadEditField("maximumDamage").json);
            Assert.Equal(INITIAL_RANGE, ReadEditField("damage").json);
            EditorActionResult replaced = Finish(actions.Execute(PropertyEdit(editDamage, EXTENDED_RANGE)));
            Assert.True(replaced.succeeded, replaced.message);
            Assert.Equal(EXTENDED_RANGE, ReadEditField("damage").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal(INITIAL_RANGE, ReadEditField("damage").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal("20", ReadEditField("maximumDamage").json);
            ScenePropertyAssignment raise = Assign(ReadEditField("maximumDamage"), "30");
            ScenePropertyAssignment extend = Assign(ReadEditField("damage"), EXTENDED_RANGE);
            EditorActionRequest Ordered(params ScenePropertyAssignment[] values)
                => actions.CreateRequest(
                    SceneActionIDs.SET_PROPERTIES,
                    new ScenePropertyAssignments { assignments = values },
                    [editCounter]
                );
            Assert.False(Finish(actions.Execute(Ordered(extend, raise))).succeeded);
            EditorActionResult ordered = Finish(actions.Execute(Ordered(raise, extend)));
            Assert.True(ordered.succeeded, ordered.message);
            Assert.Equal(EXTENDED_RANGE, ReadEditField("damage").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal(INITIAL_RANGE, ReadEditField("damage").json);
            TextAsset text = product.project.assets.Load<TextAsset>(textPath);
            Guid textType = product.engine.types.GetTypeRef(typeof(TextAsset)).stableID;
            string token = $"\"asset/{text.identity.persistentID:D}/{textType:D}\"";
            const string EMPTY_LOADOUT = """{"ranges":[],"text":null}""";
            string equipped = $$$"""{"ranges":[{{{INITIAL_RANGE}}},{{{CHANGED_RANGE}}}],"text":{{{token}}}}""";
            Assert.True(Finish(actions.Execute(PropertyEdit(ReadEditField("optionalRange"), "null"))).succeeded);
            Assert.Equal("null", ReadEditField("optionalRange").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal(INITIAL_RANGE, ReadEditField("optionalRange").json);
            ScenePropertySnapshot editLoadout = ReadEditField("loadout");
            Assert.Equal(EMPTY_LOADOUT, editLoadout.json);
            EditorActionValueContract ranges = Assert.Single(editLoadout.contracts, item => item.kind == EditorActionValueKind.Sequence);
            EditorActionValueContract range = Assert.Single(editLoadout.contracts, item => item.contract == ranges.elementContract);
            Assert.Equal(["min", "max"], range.members.Select(item => item.name));
            EditorActionResult equippedResult = Finish(actions.Execute(PropertyEdit(editLoadout, equipped)));
            Assert.True(equippedResult.succeeded, equippedResult.message);
            ScenePropertySnapshot populated = ReadEditField("loadout");
            Assert.Equal(equipped, populated.json);
            Assert.True(Finish(actions.Execute(PropertyEdit(populated, EMPTY_LOADOUT))).succeeded);
            Assert.Equal(EMPTY_LOADOUT, ReadEditField("loadout").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal(equipped, ReadEditField("loadout").json);
            Assert.True(Finish(actions.Execute(new EditorActionRequest("editor/undo", []))).succeeded);
            Assert.Equal(EMPTY_LOADOUT, ReadEditField("loadout").json);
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
            AnimationControllerStarter animator = owner.AddComponent<AnimationControllerStarter>();
            animator.controller = product.project.assets.Load<AnimationAsset>(path);
            EditorActionResult saved = actions.Execute(new EditorActionRequest(SceneActionIDs.SAVE));
            Assert.True(saved.succeeded, saved.message);
            string assets = Path.Combine(project, "Assets");
            string sceneAsset = Assert.Single(Directory.GetFiles(assets, "*.iscene"));
            byte[] authoredScene = File.ReadAllBytes(sceneAsset);
            SceneAsset sceneDocument = product.project.assets.Load<SceneAsset>(AssetPath.Project(Path.GetFileName(sceneAsset)));
            EditorObjectReference openTarget = EditorObjectReference.Capture(sceneDocument);
            EditorObjectReference authoredOwner = EditorObjectReference.Capture(owner);
            EditorActionResult prefab = actions.Execute(
                actions.CreateRequest(SceneActionIDs.SAVE_PREFAB_ASSET, string.Empty, [authoredOwner])
            );
            Assert.True(prefab.succeeded, prefab.message);
            string prefabPath = prefab.values[SceneActionIDs.PATH_VALUE];
            string prefabAsset = Path.Combine(assets, prefabPath);
            byte[] authoredPrefab = File.ReadAllBytes(prefabAsset);
            Assert.True(actions.TryGetModule(out IEditorGameScenePresentation? presentation));
            actions.SetSelection(owner);
            AssertEditPanel(available: true);
            EditorHistorySnapshot authoringHistory = actions.GetHistory();
            Assert.True(authoringHistory.undoCount > 0);
            Execute("enter");
            PumpUntil(() => State().state == EditorPlayModeState.Playing);
            Assert.Equal(0, actions.GetHistory().undoCount);
            Assert.Equal(0, actions.GetHistory().redoCount);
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
            Execute("pause");
            PumpUntil(() => State().scenes.Count == 1);
            Assert.Equal(scene.identity.persistentID, Assert.Single(State().scenes).persistentID);
            Assert.True(actions.TryGetModule(out SceneQueries? playQueries));
            Assert.True(actions.TryGetModule(out AnimationDocuments? animation));
            using ScenePropertyObservation propertyInterest = playQueries!.ObserveProperties();
            using ScenePropertyObservation animationInterest = playQueries.ObserveProperties();
            EditorObjectReference playing = Assert.Single(State().scenes);
            SceneObjectSnapshot sourceScene = Assert.Single(playQueries!.GetAuthoringScenes());
            Assert.Equal(EditorObjectReference.Capture(scene), sourceScene.reference);
            Assert.NotEqual(sourceScene.reference, playing);
            Assert.False(sourceScene.isEditable);
            AssertEditPanel(available: false);
            Assert.Equal(EditorObjectReference.Capture(owner), Assert.Single(playQueries.GetObjects(sourceScene.reference)).reference);
            ScenePropertySnapshot sourceCount = playQueries.GetProperties(editCounter).Single(row => row.inspection.name == "count");
            Assert.Equal("0", sourceCount.json);
            Assert.Equal(EditorActionStatus.Rejected, actions.Execute(PropertyEdit(sourceCount, "72")).status);
            EditorObjectReference player = Assert.Single(playQueries!.GetObjects(playing)).reference;
            PumpUntil(() => Equals(actions.selection.selectedTarget, player));
            using (References.ContentReadScope content = presentation!.Capture())
            {
                Assert.Empty(content.contents);
            }
            Assert.False(actions.TryResolveIdentity(player.runtimeIdentity, out _));
            EditorObjectReference counter = playQueries.GetComponents(player)
                .Single(item => item.reference.persistentID == editCounter.persistentID)
                .reference;
            Guid target = counter.persistentID;
            var markerType = new Guid("33da2da8-c0be-4660-aa50-947b19e4d6ea");
            ExercisePausedElementEdits();
            using EditorActionClient client = actions.CreateClient();
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 1, 640, 360);
            Assert.True(Inject(EditorRuntimeInputKind.FocusAcquire, 1).succeeded);
            Assert.True(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            int historyBeforeScriptStep = actions.GetHistory().undoCount;
            Execute("step");
            Assert.Equal("1", File.ReadAllText(trace));
            Assert.Equal("True", File.ReadAllText(trace + ".pressed"));
            Assert.Equal("play-settings-probe", File.ReadAllText(trace + ".project"));
            PumpUntil(() => playQueries.GetObjects(playing).Any(static item => item.name == "Runtime"));
            Assert.Equal("True", File.ReadAllText(trace + ".action"));
            Assert.Contains(KeyCode.A, loop.inputSnapshot.keysPressed);
            EditorQueryResult monitored = ReadMonitor();
            Assert.True(monitored.succeeded, monitored.message);
            EditorInputMonitor reading = Assert.IsType<EditorInputMonitor>(monitored.value);
            Assert.Contains(KeyCode.A, reading.keysPressed);
            Assert.True(reading.actions["confirm"].pressed);
            Assert.Equal(1f, reading.actions["confirm"].x);
            Assert.Equal(new InputActionEdge("confirm", true), Assert.Single(reading.edges));
            SceneObjectSnapshot spawned = Assert.Single(playQueries.GetObjects(playing), item => item.name == "Runtime");
            Assert.Single(playQueries.GetComponents(spawned.reference));
            Assert.Equal(spawned.reference, playQueries.GetObjects(playing).Single(item => item.reference == player).parent);
            SceneObjectSnapshot extra = Assert.Single(playQueries.GetScenes(), item => item.name == "Extra");
            Assert.Equal(extra.reference.persistentID, world.ReadState().activeSceneID);
            Assert.Contains(extra.reference, State().scenes);
            Assert.Empty(playQueries.GetProperties(counter));
            Assert.Equal(ScenePropertyProjectionState.NotRequested, playQueries.GetPropertyProjectionState(counter));
            Assert.Equal("1", ReadStandaloneProperty(counter, "count").json);
            propertyInterest.SetTargets([counter]);
            Assert.Equal(ScenePropertyProjectionState.Pending, playQueries.GetPropertyProjectionState(counter));
            ScenePropertySnapshot initialCount = ReadProjectedProperty(counter, "count", "1");
            using (ScenePropertyObservation secondInterest = playQueries.ObserveProperties())
            {
                secondInterest.SetTargets([counter]);
                propertyInterest.SetTargets([]);
                Assert.Equal(ScenePropertyProjectionState.Ready, playQueries.GetPropertyProjectionState(counter));
            }
            Assert.Equal(ScenePropertyProjectionState.NotRequested, playQueries.GetPropertyProjectionState(counter));
            Assert.Empty(playQueries.GetProperties(counter));
            Assert.Equal("1", initialCount.json);
            Assert.Equal(historyBeforeScriptStep, actions.GetHistory().undoCount);
            const string PLAY_NAME = "Worker-edited Player";
            var authoringBatch = new SceneEditBatch(sourceScene);
            authoringBatch.CreateGameObject();
            AssertBatchRefused(authoringBatch);
            var boundBatch = new SceneEditBatch(Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(player)));
            boundBatch.CreateGameObject();
            Assert.True(edits!.Query(boundBatch).canSubmit);
            CheckUnavailablePick();
            ScriptExecutionSceneEdit previousEdit = ExercisePausedSceneEdits();
            PumpUntil(() => (
                world.hierarchy?.scenes.SelectMany(static item => item.objects)
                    .Any(item => item.target.persistentID == player.persistentID && item.name == PLAY_NAME) == true
            ));
            IReadOnlyList<SceneAssetSnapshot> catalog = playQueries.GetAssets();
            EditorObjectReference loadTarget = Assert.Single(catalog, static asset => asset.openTarget.HasValue).openTarget!.Value;
            SceneAssetSnapshot template = Assert.Single(catalog, static asset => asset.prefabTarget.HasValue);
            Assert.Equal(prefabPath, template.path);
            Assert.Null(template.openTarget);
            AssertPlayEditRejected(
                new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [loadTarget]),
                EditorActionStatus.Unavailable
            );
            AssertPlayEditRejected(new EditorActionRequest("editor/open", [openTarget]));
            AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
            AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.UNLOAD_SCENE, [sourceScene.reference]));
            AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.SET_ACTIVE_SCENE, [playing]));
            EditorObjectReference[] sceneOrder = playQueries.GetScenes().Select(static item => item.reference).ToArray();
            int newIndex = sceneOrder[0] == playing ? 1 : 0;
            AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.SET_SCENE_INDEX, newIndex, [playing]));
            AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.SAVE), EditorActionStatus.Unavailable);
            AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.SAVE_SCENE_TO_DIRECTORY, string.Empty, [playing]));
            AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.SAVE_PREFAB_ASSET, string.Empty, [player]));
            AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.OVERWRITE_PREFAB_ASSET, prefabPath, [authoredOwner]));
            Assert.Equal(sourceScene.reference, Assert.Single(playQueries.GetAuthoringScenes()).reference);
            Assert.Equal(sceneOrder, playQueries.GetScenes().Select(static item => item.reference));
            Assert.Equal(extra.reference.persistentID, world.ReadState().activeSceneID);
            Assert.Equal(1, world.acknowledgedFrame);
            Execute("step");
            Assert.Equal("False", File.ReadAllText(trace + ".pressed"));
            Assert.Equal("False", File.ReadAllText(trace + ".action"));
            Assert.Equal(first, world.active);
            Assert.Equal(2, State().frameCount);
            Assert.Contains(playQueries.GetObjects(playing), item => item.reference == spawned.reference);
            Assert.Single(world.ReadState().sceneIDs);
            Assert.Null(world.ReadProperty(target, "checkpoint"));
            Assert.Equal("2", world.ReadProperty(target, "count"));
            ScriptExecutionHierarchyScene beforeFailedCopy = Assert.Single(ReadHierarchy(first).scenes);
            ScriptExecutionHierarchyObject copySource = Assert.Single(beforeFailedCopy.objects);
            int historyBeforeFailedCopy = actions.GetHistory().undoCount;
            long removeSequence = previousEdit.sequence + 1;
            Assert.Equal(ScriptExecutionSceneEditState.Fault, RemoveProjectedComponent(counter, removeSequence));
            ScriptExecutionHierarchyScene afterFailedRemoval = Assert.Single(ReadHierarchy(first).scenes);
            Assert.Equal(beforeFailedCopy.elementRevision, afterFailedRemoval.elementRevision);
            Assert.Equal(copySource.components, Assert.Single(afterFailedRemoval.objects).components.AsEnumerable());
            Assert.Equal(historyBeforeFailedCopy, actions.GetHistory().undoCount);
            long copySequence = removeSequence + 1;
            var rejectedCopy = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(copySequence),
                copySequence,
                ScriptExecutionSceneEditOperation.DuplicateSubtree,
                [copySource.target],
                [beforeFailedCopy.scene],
                destination: beforeFailedCopy.scene.scene,
                subtreePlacements: [new ScriptExecutionScenePlacement(
                    beforeFailedCopy.scene.scene,
                    copySource.parent,
                    copySource.index + 1
                )],
                sourcePlacements: [new ScriptExecutionScenePlacement(beforeFailedCopy.scene.scene, copySource.parent, copySource.index)]
            );
            Assert.Equal(ScriptExecutionSceneEditState.Fault, Exchange(first, rejectedCopy).state);
            ScriptExecutionHierarchyScene afterFailedCopy = Assert.Single(ReadHierarchy(first).scenes);
            Assert.Equal(beforeFailedCopy.scene.revision, afterFailedCopy.scene.revision);
            Assert.Equal(copySource.target, Assert.Single(afterFailedCopy.objects).target);
            Assert.Equal(historyBeforeFailedCopy, actions.GetHistory().undoCount);
            Execute("step");
            PumpUntil(() => playQueries.FindHierarchyTarget(extra.reference) is null);
            Assert.Equal(playing, Assert.Single(playQueries.GetScenes()).reference);
            Assert.Throws<ArgumentException>(() => playQueries.GetObjects(extra.reference));
            SceneObjectSnapshot survivor = Assert.Single(playQueries.GetObjects(playing));
            Assert.Equal(player, survivor.reference);
            Assert.Equal(playing, survivor.parent);
            Assert.Throws<ArgumentException>(() => playQueries.GetComponents(spawned.reference));
            Assert.Equal("3", ReadProjectedProperty(counter, "count", "3").json);
            ScriptExecutionHierarchyScene beforeRollback = Assert.Single(ReadHierarchy(first).scenes);
            long rollbackSequence = copySequence + 1;
            ScriptExecutionSceneEdit copyWithFailingSetter = rejectedCopy with
            {
                requestID = ScriptExecutionSceneEdit.CreateRequestID(rollbackSequence),
                sequence = rollbackSequence,
                revisions = [beforeRollback.scene]
            };
            Assert.Equal(ScriptExecutionSceneEditState.OutcomeUnknown, Exchange(first, copyWithFailingSetter).state);
            ScriptExecutionHierarchyScene afterRollback = Assert.Single(ReadHierarchy(first).scenes);
            Assert.Equal(copySource.target, Assert.Single(afterRollback.objects).target);
            Assert.Equal(historyBeforeFailedCopy, actions.GetHistory().undoCount);
            long restoreSequence = ExerciseFailedElementRestore(afterRollback, rollbackSequence + 1);
            Execute("step");
            PumpUntil(() => playQueries.GetComponents(player).Any(item => item.typeID == markerType));
            EditorObjectReference marker = Assert.Single(
                playQueries.GetComponents(player),
                item => item.typeID == markerType
            ).reference;
            int historyBeforeReferencedRemove = actions.GetHistory().undoCount;
            long referencedRemoveSequence = restoreSequence + 1;
            Assert.Equal(ScriptExecutionSceneEditState.Conflict, RemoveProjectedComponent(marker, referencedRemoveSequence));
            Assert.Equal(historyBeforeReferencedRemove, actions.GetHistory().undoCount);
            Assert.NotNull(playQueries.FindHierarchyTarget(marker));
            Execute("step");
            PumpUntil(() => playQueries.GetSystems(playing).Count == 1);
            EditorObjectReference system = Assert.Single(playQueries.GetSystems(playing)).reference;
            ScenePropertySnapshot readOnly = ReadProjectedProperty(marker, "created", "4");
            Assert.True(readOnly.inspection.isReadOnly);
            long readOnlySequence = referencedRemoveSequence + 1;
            var denied = new ScriptExecutionSceneEdit(
                ScriptExecutionSceneEdit.CreateRequestID(readOnlySequence),
                readOnlySequence,
                ScriptExecutionSceneEditOperation.SetProperties,
                [],
                [],
                properties: [
                    new ScriptExecutionScenePropertyEdit(
                        new ScriptExecutionSceneTarget(marker.persistentID, marker.runtimeIdentity.runtimeID),
                        new ScriptExecutionPropertyChange("created", readOnly.contracts[0].contract, "4", "91")
                    )
                ]
            );
            Assert.Equal(ScriptExecutionSceneEditState.Rejected, Exchange(first, denied).state);
            Assert.Equal("4", world.ReadProperty(marker.persistentID, "created"));
            string beforeBatch = Assert.IsType<string>(world.ReadProperty(target, "count"));
            ScenePropertySnapshot countProperty = ReadProjectedProperty(counter, "count", beforeBatch);
            ScenePropertySnapshot limitProperty = ReadProjectedProperty(counter, "limit", "0");
            long conflictSequence = readOnlySequence + 1;
            var counterTarget = new ScriptExecutionSceneTarget(counter.persistentID, counter.runtimeIdentity.runtimeID);
            ScriptExecutionSceneEdit conflictingBatch = denied with
            {
                requestID = ScriptExecutionSceneEdit.CreateRequestID(conflictSequence),
                sequence = conflictSequence,
                properties =
                [
                    new ScriptExecutionScenePropertyEdit(
                        counterTarget,
                        new ScriptExecutionPropertyChange("count", countProperty.contracts[0].contract, beforeBatch, "500")
                    ),
                    new ScriptExecutionScenePropertyEdit(
                        counterTarget,
                        new ScriptExecutionPropertyChange("limit", limitProperty.contracts[0].contract, "1", "8")
                    )
                ]
            };
            Assert.Equal(ScriptExecutionSceneEditState.Conflict, Exchange(first, conflictingBatch).state);
            Assert.Equal(beforeBatch, world.ReadProperty(target, "count"));
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            long replaySequence = conflictSequence + 1;
            ScriptExecutionSceneEdit unachievableReplay = conflictingBatch with
            {
                requestID = ScriptExecutionSceneEdit.CreateRequestID(replaySequence),
                sequence = replaySequence,
                properties =
                [
                    conflictingBatch.properties[0],
                    new ScriptExecutionScenePropertyEdit(
                        counterTarget,
                        new ScriptExecutionPropertyChange("limit", limitProperty.contracts[0].contract, "0", "20")
                    )
                ],
                requireExactProperties = true
            };
            Assert.Equal(ScriptExecutionSceneEditState.Conflict, Exchange(first, unachievableReplay).state);
            Assert.Equal(beforeBatch, world.ReadProperty(target, "count"));
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            Execute("step");
            PumpUntil(() => playQueries.FindHierarchyTarget(marker) is null);
            Assert.Throws<ArgumentException>(() => playQueries.GetProperties(marker));
            Assert.Equal(ScenePropertyProjectionState.Retired, playQueries.GetPropertyProjectionState(marker));
            Assert.Equal(system, Assert.Single(playQueries.GetSystems(playing)).reference);
            Execute("step");
            PumpUntil(() => playQueries.FindHierarchyTarget(system) is null);
            Assert.Throws<ArgumentException>(() => playQueries.GetProperties(system));
            Assert.Empty(playQueries.GetSystems(playing));
            Assert.Equal("7", ReadProjectedProperty(counter, "count", "7").json);
            Assert.Equal(first, world.active);
            Execute("resume");
            long inspectionFrame = loop.acknowledgedFrame;
            string? inspectedCount = playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json;
            PumpUntil(() => (
                loop.acknowledgedFrame > inspectionFrame
                && playQueries.GetProperties(counter).Single(row => row.inspection.name == "count").json != inspectedCount
            ));
            long startFrame = loop.acknowledgedFrame;
            // Block the Editor update loop while the worker drives the simulation.
            Thread.Sleep(250);
            Execute("pause");
            long stopped = State().acknowledgedFrame;
            Assert.True(stopped > startFrame);
            Assert.Equal(stopped, loop.acknowledgedFrame);
            EditorActionResult stepped = Finish(
                actions.Execute(actions.CreateRequest("play-mode/step", new EditorFrameStep { frames = 4 }, []))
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
            Assert.Equal(ScenePropertyProjectionState.Ready, playQueries.GetPropertyProjectionState(counter));
            Assert.False(Directory.Exists(expired));
            Assert.True(Directory.Exists(activeDirectory));
            Execute("pause");
            long before = State().frameCount;
            Assert.True(before > 1);
            Assert.Equal(before.ToString(), File.ReadAllText(trace));
            EditorHistorySnapshot beforeReload = actions.GetHistory();
            Assert.True(beforeReload.undoCount > 0);
            Assert.True(beforeReload.redoCount > 0);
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
                Assert.Equal(world.active!.Value, Assert.IsType<ScriptExecutionHierarchy>(world.hierarchy).identity);
                Assert.False(compilationModal.TryGetProgress(out _));
                Assert.Equal(world.active.Value.generation, viewportGeneration);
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
            PumpUntil(() => world.hierarchy?.identity == world.active);
            Assert.NotEqual(first, world.hierarchy!.identity);
            ScriptExecutionHierarchy inherited = ReadHierarchy(world.active.Value);
            Assert.Equal(world.active.Value, inherited.identity);
            Assert.Equal(
                PLAY_NAME,
                Assert.Single(
                    inherited.scenes.SelectMany(static scene => scene.objects),
                    item => item.target.persistentID == player.persistentID
                ).name
            );
            Assert.Equal(SceneEditStatus.TargetUnavailable, AssertBatchRefused(boundBatch));
            EditorHistorySnapshot retiredHistory = actions.GetHistory();
            Assert.False(retiredHistory.canUndo);
            Assert.Contains("worker generation", retiredHistory.undoUnavailableReason);
            Assert.False(retiredHistory.canRedo);
            Assert.Contains("worker generation", retiredHistory.redoUnavailableReason);
            Assert.Equal(beforeReload.undoCount, retiredHistory.undoCount);
            Assert.Equal(beforeReload.redoCount, retiredHistory.redoCount);
            long retiredHistoryFrame = world.acknowledgedFrame;
            AssertPlayEditRejected(new EditorActionRequest("editor/undo"), EditorActionStatus.Unavailable);
            AssertPlayEditRejected(new EditorActionRequest("editor/redo"), EditorActionStatus.Unavailable);
            Assert.Equal(retiredHistory.redoCount, actions.GetHistory().redoCount);
            Assert.Equal(retiredHistoryFrame, world.acknowledgedFrame);
            Assert.Equal(
                EditorActionStatus.TargetUnavailable,
                actions.Execute(new EditorActionRequest(SceneActionIDs.RENAME, [player])).status
            );
            Assert.Equal(ScriptExecutionSceneEditState.TargetUnavailable, Exchange(first, previousEdit).state);
            Assert.Equal(ScenePropertyProjectionState.Retired, playQueries.GetPropertyProjectionState(counter));
            counter = playQueries.GetComponents(
                playQueries.GetObjects(Assert.Single(playQueries.GetScenes()).reference)
                    .Single(item => item.reference.persistentID == player.persistentID).reference
            ).Single(item => item.reference.persistentID == target).reference;
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 2, 640, 360);
            Assert.False(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            // The previous worker also received explicit replay IDs. Use the new owner for Editor-issued writes.
            ScenePropertySnapshot runningLimit = ReadProjectedProperty(counter, "limit", "0");
            Execute("resume");
            PumpUntil(() => world.canSubmitPropertyEdit);
            using (ScenePropertyEdit drag = edits!.BeginPropertyEdit(runningLimit))
            {
                EditorActionResult update = drag.Update(4);
                Assert.True(update.succeeded, update.message);
                _ = ReadProjectedProperty(counter, "limit", "4");
                PumpUntil(() => playQueries.GetProperties(counter).Any(row => (
                    row.inspection.name == "limit" && !row.inspection.isVisible && row.canWrite
                )));
                Assert.True(drag.Update(5).succeeded);
                _ = ReadProjectedProperty(counter, "limit", "5");
                Assert.True(world.isEditingProperties);
                Task<EditorActionResult> rollback = drag.CancelAsync();
                PumpUntil(() => rollback.IsCompleted);
                EditorActionResult result = rollback.GetAwaiter().GetResult();
                Assert.True(result.succeeded, result.message);
                Assert.False(world.isEditingProperties);
                _ = ReadProjectedProperty(counter, "limit", "0");
            }
            EditorObjectReference livePlayer = playQueries.FindHierarchyTarget(counter)!.parent!.Value;
            EditorObjectReference liveTransform = playQueries.GetComponents(livePlayer)
                .Single(item => item.typeName == typeof(Transform).FullName).reference;
            const string LIVE_START = """{"x":2,"y":0,"z":0}""";
            const string LIVE_END = """{"x":3,"y":1,"z":0}""";
            ScenePropertySnapshot livePosition = ReadProjectedProperty(liveTransform, "localPosition", LIVE_START);
            Assert.True(livePosition.canWrite, livePosition.readOnlyReason);
            SetProjectedProperty(livePosition, LIVE_END);
            _ = ReadProjectedProperty(liveTransform, "localPosition", LIVE_END);
            FinishEdit(new EditorActionRequest("editor/undo", []));
            _ = ReadProjectedProperty(liveTransform, "localPosition", LIVE_START);
            FinishEdit(actions.CreateRequest(SceneActionIDs.RENAME, "Live Player", [livePlayer]));
            PumpUntil(() => playQueries.FindHierarchyTarget(livePlayer)?.name == "Live Player");
            FinishEdit(new EditorActionRequest("editor/undo", []));
            PumpUntil(() => playQueries.FindHierarchyTarget(livePlayer)?.name == PLAY_NAME);
            EditorActionRequest addLive = actions.CreateRequest(SceneActionIDs.ADD_COMPONENT, new TypeRef(markerType), [livePlayer]);
            EditorActionResult addition = FinishAction(addLive);
            Assert.True(addition.succeeded, addition.message);
            EditorObjectReference liveMarker = Assert.Single(addition.objects);
            PumpUntil(() => playQueries.FindHierarchyTarget(liveMarker) is not null && world.canSubmitSceneEdit);
            _ = ReadProjectedProperty(liveMarker, "created", "1");
            FinishEdit(new EditorActionRequest("editor/undo", []));
            PumpUntil(() => playQueries.FindHierarchyTarget(liveMarker) is null);
            Assert.True(world.isRunning);
            Execute("pause");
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
            EditorActionResult until = Finish(
                actions.Execute(
                    actions.CreateRequest(
                        "runtime/run-until",
                        new EditorRunUntil { property = "count", value = (continued + 30).ToString(), maxFrames = 3 },
                        new[] { counter }
                    )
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
            ScenePropertySnapshot current = ReadProjectedProperty(counter, "count", (continued + 40).ToString());
            Assert.Equal((continued + 40).ToString(), current.json);
            Assert.False(playQueries.FindHierarchyTarget(EditorObjectReference.Capture(owner))!.isEditable);
            object? compilation = scripting.lastCompilation;
            SetParameter(speed with { defaultFloat = 7f });
            SetParameter(running with { defaultBool = true });
            AnimationControllerStatus playback = ReadAnimator(7f, true);
            Assert.Equal(blend.id, playback.transition);
            Assert.True(playback.transitionProgress > 0f);
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal(playback, ReadAnimator(7f, false));
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal(playback, ReadAnimator(2f, false));
            FinishEdit(new EditorActionRequest("editor/redo", []));
            FinishEdit(new EditorActionRequest("editor/redo", []));
            ScenePropertySnapshot mask = ReadProjectedProperty(counter, "mask", """{"value":4294967295}""");
            Assert.False(mask.canWrite);
            Assert.Equal("value", Assert.Single(mask.contracts[0].members).name);
            ScenePropertySnapshot damage = ReadProjectedProperty(counter, "damage", INITIAL_RANGE);
            Assert.Equal(["min", "max"], damage.contracts[0].members.Select(item => item.name));
            Assert.True(damage.canWrite);
            Assert.False(FinishAction(PropertyEdit(damage, """{"min":30,"max":20}""")).succeeded);
            Assert.False(FinishAction(PropertyEdit(damage, """{"min":1,"max":20,"extra":0}""")).succeeded);
            Assert.Equal(INITIAL_RANGE, world.ReadProperty(target, "damage"));
            SetProjectedProperty(damage, CHANGED_RANGE);
            Assert.Equal(CHANGED_RANGE, world.ReadProperty(target, "damage"));
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal(INITIAL_RANGE, world.ReadProperty(target, "damage"));
            FinishEdit(new EditorActionRequest("editor/redo", []));
            Assert.Equal(CHANGED_RANGE, world.ReadProperty(target, "damage"));
            ScenePropertySnapshot loadout = ReadProjectedProperty(counter, "loadout", EMPTY_LOADOUT);
            SetProjectedProperty(loadout, equipped);
            Assert.Equal(equipped, world.ReadProperty(target, "loadout"));
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal(EMPTY_LOADOUT, world.ReadProperty(target, "loadout"));
            Assert.Equal(token, world.ReadProperty(target, "source"));
            Assert.False(ReadProjectedProperty(counter, "source", token).canWrite);
            string temporary = Assert.IsType<string>(world.ReadProperty(target, "temporary"));
            Assert.StartsWith("\"runtime-asset/", temporary);
            Assert.False(ReadProjectedProperty(counter, "temporary", temporary).canWrite);
            ScenePropertySnapshot notes = ReadProjectedProperty(counter, "notes", $"[{token}]");
            Assert.True(notes.canWrite);
            SetProjectedProperty(notes, "[null]");
            ScenePropertySnapshot cleared = ReadProjectedProperty(counter, "notes", "[null]");
            string invalid = token.Replace(text.identity.persistentID.ToString(), Guid.NewGuid().ToString());
            Assert.False(FinishAction(PropertyEdit(cleared, $"[{invalid}]")).succeeded);
            string wrongType = token.Replace(textType.ToString(), Guid.NewGuid().ToString());
            Assert.False(FinishAction(PropertyEdit(cleared, $"[{wrongType}]")).succeeded);
            Assert.Equal("[null]", world.ReadProperty(target, "notes"));
            FinishEdit(new EditorActionRequest("editor/undo", []));
            _ = ReadProjectedProperty(counter, "notes", $"[{token}]");
            ScenePropertySnapshot limit = ReadProjectedProperty(counter, "limit", "0");
            ScenePropertySnapshot note = ReadProjectedProperty(counter, "note", "null");
            Assert.False(FinishAction(PropertyEdit(note, temporary)).succeeded);
            ScenePropertyAssignment setNote = edits!.Assign(note, text);
            Assert.Equal(token, setNote.json);
            EditorActionRequest rejectedBatch = actions.CreateRequest(
                SceneActionIDs.SET_PROPERTIES,
                new ScenePropertyAssignments { assignments = [setNote, Assign(limit, "-1")] },
                [counter]
            );
            Assert.Equal(EditorActionStatus.Fault, FinishAction(rejectedBatch).status);
            Assert.Equal("null", world.ReadProperty(target, "note"));
            SetProjectedProperty(note, token);
            Assert.Equal(token, world.ReadProperty(target, "note"));
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal("null", world.ReadProperty(target, "note"));
            FinishEdit(new EditorActionRequest("editor/redo", []));
            Assert.Equal(token, world.ReadProperty(target, "note"));
            int undoCount = actions.GetHistory().undoCount;
            long batchFrame = State().frameCount;
            FinishEdit(PropertyBatch(current.json!, "0"));
            Assert.Equal(undoCount, actions.GetHistory().undoCount);
            Assert.Equal(EditorActionStatus.Fault, FinishAction(PropertyBatch("500", "-1")).status);
            Assert.Equal(current.json, world.ReadProperty(target, "count"));
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            Assert.Equal(undoCount, actions.GetHistory().undoCount);
            PumpUntil(() => world.canSubmitSceneEdit);
            var grouped = new SceneEditBatch(Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(counter)));
            grouped.SetProperties([Assign(current, "500")]);
            grouped.SetProperties([Assign(limit, "-1")]);
            Assert.True(edits!.Query(grouped).canSubmit);
            Assert.Equal(SceneEditStatus.Fault, FinishSubmission(edits.SubmitAsync(grouped).AsTask()).status);
            Assert.Equal(current.json, world.ReadProperty(target, "count"));
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            Assert.Equal(undoCount, actions.GetHistory().undoCount);
            PumpUntil(() => world.canSubmitSceneEdit);
            using (var canceled = new EditorEditGesture(actions, "Preview counter"))
            {
                Assert.True(canceled.Execute(PropertyEdit(current, "400")).succeeded);
                Assert.True(canceled.Cancel().succeeded);
            }
            Assert.Equal(current.json, world.ReadProperty(target, "count"));
            using (var gesture = new EditorEditGesture(actions, "Adjust counter"))
            {
                Assert.True(gesture.Execute(PropertyBatch("450", "5")).succeeded);
                Assert.True(gesture.Execute(PropertyBatch("500", "20")).succeeded);
                Assert.Equal(current.json, world.ReadProperty(target, "count"));
                Assert.True(Finish(gesture.Commit()).succeeded);
            }
            Assert.Equal("500", world.ReadProperty(target, "count"));
            Assert.Equal("8", world.ReadProperty(target, "limit"));
            Assert.Equal(undoCount + 1, actions.GetHistory().undoCount);
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal((continued + 40).ToString(), world.ReadProperty(target, "count"));
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            FinishEdit(new EditorActionRequest("editor/redo", []));
            Assert.Equal("500", world.ReadProperty(target, "count"));
            Assert.Equal("8", world.ReadProperty(target, "limit"));
            Assert.Equal(batchFrame, State().frameCount);
            Execute("step");
            Assert.Equal("510", File.ReadAllText(trace));
            ScenePropertySnapshot edited = ReadProjectedProperty(counter, "count", "510");
            EditorActionResult conflict = FinishAction(new EditorActionRequest("editor/undo", []));
            Assert.False(conflict.succeeded);
            Assert.Equal("510", world.ReadProperty(target, "count"));
            Assert.Equal(published, world.active);
            Assert.Same(compilation, scripting.lastCompilation);
            playback = ReadAnimator(7f, true, playback.transitionProgress);
            long pausedFrame = State().frameCount;
            WriteScript("invalid +");
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Failed);
            Assert.Equal(published, world.active);
            Assert.Equal(pausedFrame, State().frameCount);
            Assert.Equal(playback, ReadAnimator(7f, true));
            Assert.True(State().paused);
            Assert.Equal("510", world.ReadProperty(target, "count"));
            EditorObjectReference currentPlayer = Assert.Single(
                playQueries.GetObjects(Assert.Single(playQueries.GetScenes()).reference),
                item => item.reference.persistentID == player.persistentID
            ).reference;
            EditorObjectReference boundTransform = playQueries.GetComponents(currentPlayer)
                .Single(item => item.typeName == typeof(Transform).FullName).reference;
            string originalPosition = Assert.IsType<string>(world.ReadProperty(boundTransform.persistentID, "localPosition"));
            using ScenePropertyObservation drawerInterest = playQueries.ObserveProperties();
            drawerInterest.SetTargets([boundTransform]);
            PumpUntil(() => playQueries.GetProperties(boundTransform).Any(item => item.inspection.name == "localPosition"));
            ScenePropertySnapshot boundPosition = playQueries.GetProperties(boundTransform)
                .Single(item => item.inspection.name == "localPosition");
            Assert.Equal(originalPosition, boundPosition.json);
            bool submitted = false;
            (EditorPanelContent queuedDrawer, Action queuedClick) = OpenPositionDrawer(boundPosition, _ => submitted = true);
            queuedClick();
            Assert.False(submitted);
            WriteScript("20", allowCountEdits: false);
            PumpUntil(() => world.isPreparing);
            SetParameter(speed with { defaultFloat = 9f });
            SetProjectedProperty(edited, "500");
            propertyInterest.SetTargets([]);
            ScenePropertySnapshot unobserved = ReadStandaloneProperty(counter, "limit");
            Assert.Equal("8", unobserved.json);
            SetProjectedProperty(unobserved, "6");
            EditorHistorySnapshot beforePropertyHandoff = actions.GetHistory();
            Assert.Equal("500", world.ReadProperty(target, "count"));
            PumpUntil(() => world.active != published);
            Assert.Equal(pausedFrame, State().frameCount);
            Assert.Equal(playback, ReadAnimator(9f, true));
            Assert.Equal("500", world.ReadProperty(target, "count"));
            AssertRetiredProperty(edited);
            AssertRetiredProperty(note);
            Assert.Equal(token, world.ReadProperty(target, "note"));
            Assert.False(actions.AdvancePropertyDrawer(queuedDrawer));
            queuedClick();
            Assert.False(actions.AdvancePropertyDrawer(queuedDrawer));
            Assert.False(submitted);
            Assert.Equal(originalPosition, world.ReadProperty(boundTransform.persistentID, "localPosition"));
            PumpUntil(() => actions.GetHistory().canUndo);
            Assert.Equal(beforePropertyHandoff.undoCount, actions.GetHistory().undoCount);
            FinishEdit(new EditorActionRequest("editor/undo", []));
            Assert.Equal("8", world.ReadProperty(target, "limit"));
            PumpUntil(
                () => actions.GetHistory().undoUnavailableReason?.Contains("no longer allows writes", StringComparison.Ordinal) == true
            );
            EditorHistorySnapshot rejectedHistory = actions.GetHistory();
            AssertPlayEditRejected(new EditorActionRequest("editor/undo"), EditorActionStatus.Unavailable);
            Assert.Equal(rejectedHistory.undoCount, actions.GetHistory().undoCount);
            Assert.Equal(rejectedHistory.redoCount, actions.GetHistory().redoCount);
            PumpUntil(() => actions.GetHistory().canRedo);
            FinishEdit(new EditorActionRequest("editor/redo", []));
            Assert.Equal("6", world.ReadProperty(target, "limit"));
            Assert.Equal(pausedFrame, State().frameCount);
            Execute("step");
            Assert.Equal("520", File.ReadAllText(trace));
            AnimationControllerStatus advanced = ReadAnimator(9f, true, playback.transitionProgress);
            PumpUntil(
                () => actions.GetHistory().undoUnavailableReason?.Contains("does not match History", StringComparison.Ordinal) == true
            );
            AssertPlayEditRejected(new EditorActionRequest("editor/undo"), EditorActionStatus.Unavailable);
            Assert.Equal(beforePropertyHandoff.undoCount, actions.GetHistory().undoCount);
            Assert.Equal(beforePropertyHandoff.redoCount, actions.GetHistory().redoCount);
            Assert.Equal(advanced, ReadAnimator(9f, true));
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Ready);
            ScriptExecutionIdentity beforeTypeChange = world.active!.Value;
            WriteScript("21", allowCountEdits: false, replaceCounter: true);
            PumpUntil(() => world.active != beforeTypeChange);
            AssertRejectedPropertyUndo("A property owner has retired.");
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Ready);
            ScriptExecutionIdentity beforeRemoval = world.active!.Value;
            WriteScript("22", allowCountEdits: false, limitName: "capacity");
            PumpUntil(() => world.active != beforeRemoval);
            AssertRejectedPropertyUndo("no longer exposes 'limit'");
            PumpUntil(() => scripting.state == EditorScriptCompilationState.Ready);
            ScriptExecutionIdentity beforeContractChange = world.active!.Value;
            WriteScript("30", allowCountEdits: false, changeLimitContract: true);
            PumpUntil(() => world.active != beforeContractChange);
            AssertRejectedPropertyUndo("recorded contract");
            EditorObjectReference activeCounter = Assert.Single(
                playQueries.GetComponents(
                    Assert.Single(
                        playQueries.GetScenes().SelectMany(scene => playQueries.GetObjects(scene.reference)),
                        item => item.reference.persistentID == owner.identity.persistentID
                    ).reference
                ),
                item => item.reference.persistentID == target
            ).reference;
            ExercisePropertyPanel(activeCounter);
            Assert.Equal(1, actions.GetHistory().redoCount);
            ScenePropertySnapshot unrestorable = ReadProjectedProperty(activeCounter, "limit", "0");
            undoCount = actions.GetHistory().undoCount;
            Assert.Equal(EditorActionStatus.OutcomeUnknown, FinishAction(PropertyEdit(unrestorable, "-3")).status);
            Assert.Equal("0", world.ReadProperty(target, "limit"));
            Assert.Contains(
                ReadHierarchy(world.active!.Value).scenes.SelectMany(static scene => scene.objects),
                static item => item.name == "Setter side effect"
            );
            Assert.Equal(undoCount, actions.GetHistory().undoCount);
            Assert.Equal(EditorActionStatus.OutcomeUnknown, FinishAction(PropertyEdit(unrestorable, "-2")).status);
            Assert.Equal("-2", world.ReadProperty(target, "limit"));
            Assert.Equal(undoCount, actions.GetHistory().undoCount);
            Execute("step");
            AssertRejectedPropertyUndo("A property owner has retired.", expectedPanelRedo: 1);

            void AssertRejectedPropertyUndo(
                string reason,
                int expectedPanelRedo = 0
            ) {
                PumpUntil(() => actions.GetHistory().undoUnavailableReason?.Contains(reason, StringComparison.Ordinal) == true);
                AssertPlayEditRejected(new EditorActionRequest("editor/undo"), EditorActionStatus.Unavailable);
                Assert.Equal(beforePropertyHandoff.undoCount, actions.GetHistory().undoCount);
                Assert.Equal(beforePropertyHandoff.redoCount + expectedPanelRedo, actions.GetHistory().redoCount);
            }

            Execute("exit");
            PumpUntil(() => State().state == EditorPlayModeState.Editing);
            EditorHistorySnapshot restoredHistory = actions.GetHistory();
            Assert.Equal(authoringHistory.undoCount, restoredHistory.undoCount);
            Assert.Equal(authoringHistory.redoCount, restoredHistory.redoCount);
            Assert.Equal(authoringHistory.undoName, restoredHistory.undoName);
            Assert.Equal(authoringHistory.redoName, restoredHistory.redoName);
            AssertEditPanel(available: true);
            Assert.Null(world.active);
            Assert.Null(world.hierarchy);
            Assert.Null(playQueries.FindHierarchyTarget(activeCounter));
            Assert.Equal(ScenePropertyProjectionState.Retired, playQueries.GetPropertyProjectionState(activeCounter));
            Assert.Throws<ArgumentException>(() => playQueries.GetProperties(activeCounter));
            Assert.True(playQueries.FindHierarchyTarget(EditorObjectReference.Capture(owner))!.isEditable);
            Assert.Same(owner, Assert.Single(scene.GetObjects()));
            Assert.Equal(authoredName, owner.name);
            Assert.Null(owner.transform.parent);
            Assert.Equal("0", playQueries.GetProperties(editCounter).Single(row => row.inspection.name == "count").json);
            Assert.Equal("null", playQueries.GetProperties(editCounter).Single(row => row.inspection.name == "note").json);
            Assert.Equal(authoredScene, File.ReadAllBytes(sceneAsset));
            Assert.Equal(authoredPrefab, File.ReadAllBytes(prefabAsset));
            Assert.Equal(sceneAsset, Assert.Single(Directory.GetFiles(assets, "*.iscene")));
            Assert.Equal(prefabAsset, Assert.Single(Directory.GetFiles(assets, "*.iprefab")));

            Assert.False(animator.started);
            Assert.Equal(2f, animator.controller!.parameters.Single(item => item.id == speed.id).defaultFloat);

            (EditorPanelContent drawer, Action click) OpenPositionDrawer(
                ScenePropertySnapshot position,
                Action<string> submit
            ) {
                EditorObjectReference transform = position.target;
                EditorPanelContent drawer = Assert.IsType<EditorPanelContent>(
                    actions.OpenPropertyDrawer(
                        typeof(Transform),
                        new EditorInspectorTarget(reference: transform),
                        position.inspection.name,
                        position.json!,
                        submit,
                        () => State().paused && playQueries.FindHierarchyTarget(transform) is not null
                    )
                );
                Action? click = null;
                drawer.Present(
                    _ => throw new InvalidOperationException(),
                    (
                        _,
                        activate
                    ) => click = activate
                );
                Assert.NotNull(click);
                return (drawer, click);
            }

            void ExercisePropertyPanel(EditorObjectReference component)
            {
                _ = ReadProjectedProperty(component, "limit", "0");
                EditorPanelExtension panel = Assert.Single(runtime.panels, item => item.id == "tests.scene-properties");
                PropertyPanel? view = null;
                Assert.True(panel.TryPresent<PropertyPanel>(item => view = item));
                Assert.NotNull(view);
                EditorPanelContent? original = view.content;
                Assert.True(actions.TrySetSelection([component], component));
                PumpUntil(() => view.content != original);
                EditorPanelContent content = Assert.IsType<EditorPanelContent>(view.content);
                List<string> labels = [];
                Action? click = null;
                content.Present(labels.Add, (
                    label,
                    activate
                ) =>
                {
                    Assert.Equal("limit", label);
                    click = activate;
                });
                Assert.Contains("count", labels);
                Assert.Contains("Hierarchy available", labels);
                Assert.NotNull(click);
                int before = actions.GetHistory().undoCount;
                click();
                content.Advance();
                PumpUntil(() => actions.GetHistory().undoCount == before + 1);
                Assert.Equal("5", world.ReadProperty(component.persistentID, "limit"));
                Assert.Equal("5", ReadProjectedProperty(component, "limit", "5").json);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                Assert.Equal("0", world.ReadProperty(component.persistentID, "limit"));
                actions.SetSelection(null);
                PumpUntil(() => view.content != content);
                click();
                content.Advance();
                Assert.Equal(before, actions.GetHistory().undoCount);
                Assert.Equal("0", world.ReadProperty(component.persistentID, "limit"));
            }

            void AssertEditPanel(bool available)
            {
                EditorPanelExtension panel = Assert.Single(runtime.panels, item => item.id == "tests.scene-edit");
                Assert.True(panel.isOpen);
                Assert.Equal(available ? null : "Only available in Edit mode.", panel.modeUnavailableReason);
                Assert.True(panel.TryPresent<EditorContentPanel>(view => Assert.Equal(available, view.content is not null)));
            }

            SceneEditResult FinishSubmission(System.Threading.Tasks.Task<SceneEditResult> submission)
            {
                PumpUntil(() => submission.IsCompleted);
                return submission.GetAwaiter().GetResult();
            }

            SceneEditStatus AssertBatchRefused(SceneEditBatch request)
            {
                SceneEditResult refusal = Assert.IsType<SceneEditResult>(edits!.Query(request).refusal);
                Assert.False(refusal.succeeded);
                System.Threading.Tasks.ValueTask<SceneEditResult> submission = edits.SubmitAsync(request);
                Assert.True(submission.IsCompletedSuccessfully);
                Assert.Equal(refusal.status, submission.Result.status);
                return refusal.status;
            }

            ScriptExecutionSceneEdit ExercisePausedSceneEdits()
            {
                const string DEFAULT_POSITION = """{"x":0,"y":0,"z":0}""";
                const string DEFAULT_SCALE = """{"x":1,"y":1,"z":1}""";
                const string DEFAULT_ROTATION = """{"x":0,"y":0,"z":0,"w":1}""";
                const string ROTATED = """{"x":0.70710677,"y":0.70710677,"z":0,"w":0}""";
                ScriptExecutionHierarchy before = ReadHierarchy(first);
                Assert.Equal(first, before.identity);
                ScriptExecutionHierarchyScene playingScene = Assert.Single(
                    before.scenes,
                    item => item.scene.scene.persistentID == playing.persistentID
                );
                ScriptExecutionHierarchyObject moving = Assert.Single(
                    playingScene.objects,
                    item => item.target.persistentID == player.persistentID
                );
                Assert.Equal(spawned.reference.persistentID, moving.parent?.persistentID);

                EditorActionRequest move = actions.CreateRequest(
                    SceneActionIDs.MOVE_GAME_OBJECTS,
                    new SceneObjectMove { expectedHierarchyRevision = playingScene.scene.revision },
                    [player, playing]
                );
                int beforeMove = actions.GetHistory().undoCount;
                long moveFrame = world.acknowledgedFrame;
                FinishEdit(move);
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.parent == playing);
                Assert.Equal(beforeMove + 1, actions.GetHistory().undoCount);
                Assert.Equal(0, actions.GetHistory().redoCount);
                ScriptExecutionHierarchyScene moved = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == playingScene.scene.scene
                );
                Assert.Null(moved.objects.Single(item => item.target == moving.target).parent);

                PumpUntil(() => actions.history.canUndo);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.parent == spawned.reference);
                Assert.Equal(beforeMove, actions.GetHistory().undoCount);
                Assert.Equal(1, actions.GetHistory().redoCount);
                Assert.Equal(
                    moving.parent,
                    ReadHierarchy(first).scenes.SelectMany(static scene => scene.objects)
                        .Single(item => item.target == moving.target).parent
                );
                PumpUntil(() => actions.history.canRedo);
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.parent == playing);

                int retainedHistory = actions.GetHistory().undoCount;
                Assert.Equal(moveFrame, world.ReadState().frameCount);
                Assert.Equal(beforeMove + 1, retainedHistory);
                Assert.Equal(0, actions.GetHistory().redoCount);
                ScriptExecutionHierarchyScene beforeBlockedDelete = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == playingScene.scene.scene
                );
                EditorActionResult blockedDelete = FinishAction(
                    new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [spawned.reference])
                );
                Assert.Equal(EditorActionStatus.Conflict, blockedDelete.status);
                Assert.NotNull(playQueries.FindHierarchyTarget(spawned.reference));
                ScriptExecutionHierarchyScene afterBlockedDelete = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == playingScene.scene.scene
                );
                Assert.Equal(beforeBlockedDelete.scene.revision, afterBlockedDelete.scene.revision);
                Assert.Equal(retainedHistory, actions.GetHistory().undoCount);

                FinishEdit(actions.CreateRequest(SceneActionIDs.RENAME, PLAY_NAME, [player]));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.name == PLAY_NAME);
                PumpUntil(() => actions.history.canUndo);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.name == moving.name);
                PumpUntil(() => actions.history.canRedo);
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.name == PLAY_NAME);

                int activationHistory = actions.GetHistory().undoCount;
                EditorActionRequest disable = actions.CreateRequest(SceneActionIDs.SET_ENABLED, false, [player]);
                FinishEdit(disable);
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.isEnabled == false);
                Assert.False(
                    ReadHierarchy(first).scenes.SelectMany(static scene => scene.objects)
                        .Single(item => item.target == moving.target).isEnabled
                );
                FinishEdit(disable);
                Assert.Equal(activationHistory + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.isEnabled == true);

                const string PLAY_TAG = "Play Only";
                int metadataHistory = actions.GetHistory().undoCount;
                EditorActionRequest tagChange = actions.CreateRequest(SceneActionIDs.SET_OBJECT_TAG, PLAY_TAG, [player, spawned.reference]);
                FinishEdit(tagChange);
                PumpUntil(() => (
                    playQueries.FindHierarchyTarget(player)?.tag == PLAY_TAG
                    && playQueries.FindHierarchyTarget(spawned.reference)?.tag == PLAY_TAG
                ));
                FinishEdit(tagChange);
                Assert.Equal(metadataHistory + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => (
                    playQueries.FindHierarchyTarget(player)?.tag == moving.tag
                    && playQueries.FindHierarchyTarget(spawned.reference)?.tag == spawned.tag
                ));
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.tag == PLAY_TAG);

                int newLayer = (moving.layerIndex + 1) % 2;
                FinishEdit(actions.CreateRequest(SceneActionIDs.SET_OBJECT_LAYER, newLayer, [player]));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.layerIndex == newLayer);
                Assert.Equal(metadataHistory + 2, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(player)?.layerIndex == moving.layerIndex);
                PumpUntil(() => world.canSubmitSceneEdit);
                int beforeBatch = actions.GetHistory().undoCount;
                SceneObjectSnapshot metadataTarget = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(player));
                SceneObjectSnapshot sceneMetadataTarget = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(playing));
                System.Threading.Tasks.ValueTask<SceneEditResult> batch = edits!.SetMetadataAsync(
                    [
                        new SceneMetadataAssignment(
                            metadataTarget,
                            name: "Batch Object",
                            tag: "Batch Tag",
                            layer: new Scene.Layers.GameLayer(newLayer)
                        ),
                        new SceneMetadataAssignment(sceneMetadataTarget, name: "Batch Scene")
                    ]
                );
                PumpUntil(() => batch.IsCompleted);
                Assert.Equal(SceneEditStatus.Applied, batch.GetAwaiter().GetResult().status);
                PumpUntil(() => (
                    playQueries.FindHierarchyTarget(player) is { name: "Batch Object", tag: "Batch Tag" } changed
                    && changed.layerIndex == newLayer && playQueries.FindHierarchyTarget(playing)?.name == "Batch Scene"
                ));
                Assert.Equal(beforeBatch + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => (
                    playQueries.FindHierarchyTarget(player) is { name: PLAY_NAME, tag: PLAY_TAG } restored
                    && restored.layerIndex == moving.layerIndex
                    && playQueries.FindHierarchyTarget(playing)?.name == sceneMetadataTarget.name
                ));
                Assert.Equal(moving.tag, owner.tag);
                Assert.Equal(moving.layerIndex, owner.layer.index);

                const string CHILD_NAME = "Initialized Play Child";
                const string CHILD_POSITION = """{"x":2,"y":3,"z":4}""";
                int creationHistory = actions.GetHistory().undoCount;
                SceneObjectSnapshot destination = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(player));
                int objectCount = playQueries.GetObjects(playing).Count;
                ulong editVersion = world.sceneEditVersion;
                SceneEditResult rejectedCreation = edits!.CreateGameObjectAsync(
                    destination,
                    CHILD_NAME,
                    new Vector3(float.NaN, 3, 4)
                ).Result;
                Assert.Equal(SceneEditStatus.Rejected, rejectedCreation.status);
                Assert.Equal(objectCount, playQueries.GetObjects(playing).Count);
                Assert.Equal(destination.hierarchyRevision, playQueries.FindHierarchyTarget(player)!.hierarchyRevision);
                Assert.Equal(editVersion, world.sceneEditVersion);
                Assert.Equal(creationHistory, actions.GetHistory().undoCount);

                var mixed = new SceneEditBatch(destination);
                mixed.CreateGameObject().name = "Lamp";
                mixed.SetProperties([new ScenePropertyAssignment { property = "missing", json = "1" }]);
                Assert.Equal(SceneEditStatus.Rejected, AssertBatchRefused(mixed));
                Assert.Equal(objectCount, playQueries.GetObjects(playing).Count);
                Assert.Equal(destination.hierarchyRevision, playQueries.FindHierarchyTarget(player)!.hierarchyRevision);
                Assert.Equal(editVersion, world.sceneEditVersion);
                Assert.Equal(creationHistory, actions.GetHistory().undoCount);

                var createBatch = new SceneEditBatch(destination);
                SceneObjectDraft draft = createBatch.CreateGameObject();
                draft.name = CHILD_NAME;
                draft.localPosition = new Vector3(2, 3, 4);
                draft.tag = " ";
                Assert.Equal(SceneEditStatus.Rejected, edits.SubmitAsync(createBatch).Result.status);
                Assert.Equal(objectCount, playQueries.GetObjects(playing).Count);
                Assert.Equal(destination.hierarchyRevision, playQueries.FindHierarchyTarget(player)!.hierarchyRevision);
                Assert.Equal(creationHistory, actions.GetHistory().undoCount);
                draft.tag = " Lamp ";
                draft.layer = new Scene.Layers.GameLayer(3);
                Assert.True(edits.Query(createBatch).canSubmit);
                Assert.Equal(editVersion, world.sceneEditVersion);
                System.Threading.Tasks.Task<SceneEditResult> creation = edits.SubmitAsync(createBatch).AsTask();
                draft.name = "Changed after admission";
                draft.tag = "Other";
                draft.layer = default;
                SceneEditResult create = FinishSubmission(creation);
                Assert.True(create.succeeded, create.message);
                EditorObjectReference created = Assert.Single(create.createdObjects);
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is { name: CHILD_NAME } child && child.parent == player);
                SceneObjectSnapshot createdChild = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(created));
                ulong createdVersion = world.sceneEditVersion;
                var cycle = new SceneEditBatch(createdChild);
                cycle.MoveGameObjects([destination], ScenePlacement.Inside);
                Assert.Equal(SceneEditStatus.Conflict, AssertBatchRefused(cycle));
                var currentCycle = new SceneEditBatch(createdChild);
                currentCycle.MoveGameObjects(
                    [Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(player))],
                    ScenePlacement.Inside
                );
                Assert.Equal(SceneEditStatus.Rejected, AssertBatchRefused(currentCycle));
                Assert.Equal(createdVersion, world.sceneEditVersion);
                EditorObjectReference createdTransform = Assert.Single(playQueries.GetComponents(created)).reference;
                _ = ReadProjectedProperty(createdTransform, "localPosition", CHILD_POSITION);
                Assert.False(actions.TryResolveIdentity(created.runtimeIdentity, out _));
                Assert.Equal(creationHistory + 1, actions.GetHistory().undoCount);
                var configure = new SceneEditBatch(createdChild);
                configure.SetEnabled(false);
                configure.SetMetadata(name: "Disabled Lamp");
                PumpUntil(() => world.canSubmitSceneEdit);
                Assert.True(edits.Query(configure).canSubmit);
                Assert.True(FinishSubmission(edits.SubmitAsync(configure).AsTask()).succeeded);
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is { name: "Disabled Lamp", isEnabled: false });
                Assert.Equal(creationHistory + 2, actions.GetHistory().undoCount);
                var staleActivation = new SceneEditBatch(createdChild);
                staleActivation.SetMetadata(tag: "Changed");
                staleActivation.SetEnabled(false);
                ulong configuredVersion = world.sceneEditVersion;
                Assert.Equal(SceneEditStatus.Conflict, AssertBatchRefused(staleActivation));
                Assert.Equal(configuredVersion, world.sceneEditVersion);
                Assert.Equal(creationHistory + 2, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is { name: CHILD_NAME, isEnabled: true, tag: "Lamp" });
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is { name: "Disabled Lamp", isEnabled: false });
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is { name: CHILD_NAME, isEnabled: true });
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(created) is null);
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => playQueries.GetObjects(playing).Any(item => item.reference.persistentID == created.persistentID));
                Assert.Null(playQueries.FindHierarchyTarget(created));
                SceneObjectSnapshot restoredChild = playQueries.GetObjects(playing)
                    .Single(item => item.reference.persistentID == created.persistentID);
                Assert.Equal(CHILD_NAME, restoredChild.name);
                Assert.Equal("Lamp", restoredChild.tag);
                Assert.Equal(3, restoredChild.layerIndex);
                EditorObjectReference restoredTransform = Assert.Single(playQueries.GetComponents(restoredChild.reference)).reference;
                ScenePropertySnapshot childPosition = ReadProjectedProperty(restoredTransform, "localPosition", CHILD_POSITION);
                EditorObjectReference parentTransform = playQueries.GetComponents(player)
                    .Single(item => item.typeName == typeof(Transform).FullName).reference;
                propertyInterest.SetTargets([restoredTransform, parentTransform]);
                PumpUntil(() => playQueries.GetProperties(parentTransform).Any(item => item.inspection.name == "localPosition"));
                ScenePropertySnapshot parentPosition = playQueries.GetProperties(parentTransform)
                    .Single(item => item.inspection.name == "localPosition");
                const string PARENT_EDIT = """{"x":9,"y":0,"z":0}""";
                const string CHILD_EDIT = """{"x":9,"y":3,"z":4}""";
                ScenePropertyAssignment parentEdit = Assign(parentPosition, PARENT_EDIT) with { targetID = parentTransform.persistentID };
                ScenePropertyAssignment childEdit = Assign(childPosition, CHILD_EDIT) with { targetID = restoredTransform.persistentID };
                EditorActionRequest Pair(ScenePropertyAssignment other)
                    => actions.CreateRequest(
                        SceneActionIDs.SET_PROPERTIES,
                        new ScenePropertyAssignments { assignments = [parentEdit, other] },
                        [restoredTransform, parentTransform]
                    );
                PumpUntil(() => world.canSubmitSceneEdit);
                var propertyBatch = new SceneEditBatch(
                    Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(restoredTransform))
                );
                ScenePropertyAssignment[] replacements = [childEdit];
                propertyBatch.SetProperties(replacements);
                replacements[0] = parentEdit;
                Assert.True(edits.Query(propertyBatch).canSubmit);
                System.Threading.Tasks.Task<SceneEditResult> propertyChange = edits.SubmitAsync(propertyBatch).AsTask();
                PumpUntil(() => propertyChange.IsCompleted);
                Assert.True(propertyChange.GetAwaiter().GetResult().succeeded);
                Assert.Equal(CHILD_EDIT, world.ReadProperty(restoredTransform.persistentID, "localPosition"));
                Assert.Equal(parentPosition.json, world.ReadProperty(parentTransform.persistentID, "localPosition"));
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => (
                    world.canSubmitSceneEdit
                    && playQueries.GetProperties(restoredTransform)
                        .Any(row => row.inspection.name == childEdit.property && row.json == CHILD_POSITION)
                    && playQueries.GetProperties(parentTransform).Any(item => item.inspection.name == "localPosition")
                ));
                AssertPlayEditRejected(Pair(parentEdit));
                AssertPlayEditRejected(Pair(childEdit with { expectedJson = parentPosition.json }), EditorActionStatus.Conflict);
                Assert.Equal(parentPosition.json, world.ReadProperty(parentTransform.persistentID, "localPosition"));
                FinishEdit(Pair(childEdit));
                Assert.Equal(creationHistory + 2, actions.GetHistory().undoCount);
                Assert.Equal(PARENT_EDIT, world.ReadProperty(parentTransform.persistentID, "localPosition"));
                Assert.Equal(CHILD_EDIT, world.ReadProperty(restoredTransform.persistentID, "localPosition"));
                FinishEdit(new EditorActionRequest("editor/undo", []));
                Assert.Equal(parentPosition.json, world.ReadProperty(parentTransform.persistentID, "localPosition"));
                Assert.Equal(CHILD_POSITION, world.ReadProperty(restoredTransform.persistentID, "localPosition"));
                SceneObjectSnapshot playerSnapshot = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(player));
                Assert.Equal(
                    SceneEditStatus.Rejected,
                    edits!.DuplicateGameObjectsAsync([playerSnapshot, restoredChild]).Result.status
                );
                Assert.Equal(creationHistory + 1, actions.GetHistory().undoCount);
                int spawnedIndex = playQueries.FindHierarchyTarget(spawned.reference)!.siblingIndex!.Value;
                int playerIndex = playQueries.FindHierarchyTarget(player)!.siblingIndex!.Value;
                EditorActionResult copy = FinishAction(
                    new EditorActionRequest(SceneActionIDs.DUPLICATE_GAME_OBJECT, [player, spawned.reference])
                );
                Assert.True(copy.succeeded, copy.message);
                Assert.Equal(2, copy.objects.Count);
                Guid[] copyIDs = copy.objects.Select(static item => item.persistentID).ToArray();
                Assert.DoesNotContain(player.persistentID, copyIDs);
                Assert.DoesNotContain(spawned.reference.persistentID, copyIDs);
                PumpUntil(() => playQueries.FindHierarchyTarget(copy.objects[0])?.siblingIndex == playerIndex + 2);
                Assert.Equal(spawnedIndex + 1, playQueries.FindHierarchyTarget(copy.objects[1])?.siblingIndex);
                Assert.Equal(playing, playQueries.FindHierarchyTarget(copy.objects[1])?.parent);
                ScriptExecutionSceneRevision copiedRevision = ReadHierarchy(first).scenes
                    .Single(item => item.scene.scene == playingScene.scene.scene).scene;
                EditorActionResult referencedCopy = FinishAction(
                    new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [copy.objects[1]])
                );
                Assert.Equal(EditorActionStatus.Conflict, referencedCopy.status);
                Assert.Equal(
                    copiedRevision,
                    ReadHierarchy(first).scenes.Single(item => item.scene.scene == playingScene.scene.scene).scene
                );
                Assert.Equal(creationHistory + 2, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, copy.objects));
                PumpUntil(() => copy.objects.All(item => playQueries.FindHierarchyTarget(item) is null));
                Assert.Equal(creationHistory + 3, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => ReadCopies().Length == 2);
                Assert.Equal(
                    new int?[] { spawnedIndex + 1, playerIndex + 2 },
                    ReadCopies().Select(static item => item.siblingIndex).Order()
                );
                Assert.All(copy.objects, item => Assert.Null(playQueries.FindHierarchyTarget(item)));
                FinishEdit(new EditorActionRequest("editor/redo", []));
                PumpUntil(() => ReadCopies().Length == 0);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => ReadCopies().Length == 2);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => ReadCopies().Length == 0);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.GetObjects(playing).All(item => item.reference.persistentID != created.persistentID));

                SceneObjectSnapshot[] ReadCopies()
                    => playQueries.GetObjects(playing)
                        .Where(item => copyIDs.Contains(item.reference.persistentID))
                        .ToArray();

                EditorActionResult createRoot = FinishAction(
                    new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [playing])
                );
                Assert.True(createRoot.succeeded, createRoot.message);
                EditorObjectReference root = Assert.Single(createRoot.objects);
                PumpUntil(() => playQueries.FindHierarchyTarget(root) is not null);
                Assert.Equal(playing, playQueries.FindHierarchyTarget(root)?.parent);
                Assert.Equal(2, playQueries.FindHierarchyTarget(root)?.siblingIndex);
                EditorObjectReference transform = Assert.Single(playQueries.GetComponents(root)).reference;
                SceneObjectSnapshot transformSnapshot = Assert.IsType<SceneObjectSnapshot>(playQueries.FindHierarchyTarget(transform));
                ScenePropertySnapshot position = ReadProjectedProperty(transform, "localPosition", DEFAULT_POSITION);
                Assert.False(actions.TryResolveIdentity(transform.runtimeIdentity, out _));
                Assert.Equal(typeof(Transform), actions.ResolveDeclaredType(transformSnapshot.typeID));
                EditorActionRequest? drawerRequest = null;
                (EditorPanelContent drawer, Action click) = OpenPositionDrawer(
                    position,
                    json => drawerRequest = PropertyEdit(position, json)
                );
                int beforeDrawer = actions.GetHistory().undoCount;
                click();
                Assert.Null(drawerRequest);
                Assert.True(actions.AdvancePropertyDrawer(drawer));
                FinishEdit(Assert.IsType<EditorActionRequest>(drawerRequest));
                const string DRAWER_POSITION = """{"x":3,"y":0,"z":0}""";
                Assert.Equal(DRAWER_POSITION, world.ReadProperty(transform.persistentID, "localPosition"));
                _ = ReadProjectedProperty(transform, "localPosition", DRAWER_POSITION);
                Assert.Equal(beforeDrawer + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                Assert.Equal(DEFAULT_POSITION, world.ReadProperty(transform.persistentID, "localPosition"));
                _ = ReadProjectedProperty(transform, "localPosition", DEFAULT_POSITION);
                _ = ReadProjectedProperty(transform, "localRotation", DEFAULT_ROTATION);
                int transformHistory = actions.GetHistory().undoCount;
                PumpUntil(() => world.canSubmitSceneEdit);
                var translation = new SceneTransformAssignment
                {
                    expectedHierarchyRevision = transformSnapshot.hierarchyRevision,
                    expectedLocalPosition = Vector3.ZERO,
                    position = new Vector3(2, 3, 4)
                };
                EditorActionRequest drag = actions.CreateRequest(SceneActionIDs.SET_TRANSFORM, translation, [transform]);
                FinishEdit(drag);
                _ = ReadProjectedProperty(transform, "localPosition", CHILD_POSITION);
                translation.position = Vector3.ZERO;
                AssertPlayEditRejected(
                    actions.CreateRequest(SceneActionIDs.SET_TRANSFORM, translation, [transform]),
                    EditorActionStatus.Conflict
                );
                Assert.Equal(transformHistory + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                _ = ReadProjectedProperty(transform, "localPosition", DEFAULT_POSITION);
                Assert.Equal(
                    SceneEditStatus.Rejected,
                    edits!.SetTransformAsync(
                        transformSnapshot,
                        new SceneTransformAssignment { position = new Vector3(float.NaN, 0, 0) }
                    ).Result.status
                );
                Assert.Equal(
                    SceneEditStatus.Rejected,
                    edits.SetTransformAsync(
                        transformSnapshot,
                        new SceneTransformAssignment { rotation = default(Quaternion) }
                    ).Result.status
                );
                Assert.Equal(
                    SceneEditStatus.Rejected,
                    edits.SetTransformAsync(
                        transformSnapshot,
                        new SceneTransformAssignment { worldSpace = true, position = Vector3.ZERO }
                    ).Result.status
                );
                var invalidChannels = new SceneTransformAssignment { worldSpace = true, position = Vector3.ZERO };
                var transformBatch = new SceneEditBatch(transformSnapshot);
                transformBatch.SetTransform(invalidChannels);
                invalidChannels.worldSpace = false;
                Assert.Equal(SceneEditStatus.Rejected, AssertBatchRefused(transformBatch));
                Assert.Equal(transformHistory, actions.GetHistory().undoCount);
                FinishEdit(
                    actions.CreateRequest(
                        SceneActionIDs.SET_TRANSFORM,
                        new SceneTransformAssignment
                        {
                            position = new Vector3(2, 3, 4),
                            rotation = new Quaternion(1, 1, 0, 0),
                            scale = new Vector3(2, 2, 2)
                        },
                        [transform]
                    )
                );
                _ = ReadProjectedProperty(transform, "localPosition", """{"x":2,"y":3,"z":4}""");
                _ = ReadProjectedProperty(transform, "localRotation", ROTATED);
                _ = ReadProjectedProperty(transform, "localScale", """{"x":2,"y":2,"z":2}""");
                Assert.Equal(transformHistory + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                _ = ReadProjectedProperty(transform, "localPosition", DEFAULT_POSITION);
                _ = ReadProjectedProperty(transform, "localRotation", DEFAULT_ROTATION);
                _ = ReadProjectedProperty(transform, "localScale", DEFAULT_SCALE);
                FinishEdit(new EditorActionRequest("editor/redo", []));
                _ = ReadProjectedProperty(transform, "localRotation", ROTATED);
                FinishEdit(new EditorActionRequest("editor/undo", []));
                drawerRequest = null;
                click();
                FinishEdit(new EditorActionRequest("editor/undo", []));
                PumpUntil(() => playQueries.FindHierarchyTarget(root) is null);
                Assert.False(actions.AdvancePropertyDrawer(drawer));
                Assert.Null(drawerRequest);
                Assert.Equal(
                    SceneEditStatus.TargetUnavailable,
                    edits.SetTransformAsync(
                        transformSnapshot,
                        new SceneTransformAssignment { position = Vector3.ZERO }
                    ).Result.status
                );

                const long COPY_SEQUENCE = 62;
                const long METADATA_SEQUENCE = COPY_SEQUENCE - 1;
                PumpUntil(() => world.canSubmitSceneEdit);
                int historyBeforeMetadataConflict = actions.GetHistory().undoCount;
                ScriptExecutionSceneTarget spawnedTarget = playingScene.objects
                    .Single(item => item.target.persistentID == spawned.reference.persistentID).target;
                Assert.Equal(
                    ScriptExecutionSceneEditState.Conflict,
                    Exchange(
                        first,
                        new ScriptExecutionSceneEdit(
                            ScriptExecutionSceneEdit.CreateRequestID(METADATA_SEQUENCE),
                            METADATA_SEQUENCE,
                            ScriptExecutionSceneEditOperation.SetMetadata,
                            [],
                            [],
                            metadata:
                            [
                                new ScriptExecutionSceneMetadataEdit(
                                    moving.target,
                                    new ScriptExecutionSceneMetadataChange(
                                        null,
                                        null,
                                        moving.layerIndex,
                                        newLayer,
                                        PLAY_NAME,
                                        "Do not apply"
                                    )
                                ),
                                new ScriptExecutionSceneMetadataEdit(
                                    spawnedTarget,
                                    new ScriptExecutionSceneMetadataChange(spawned.tag, "Do not apply", null, null)
                                )
                            ]
                        )
                    ).state
                );
                ScriptExecutionHierarchyObject unchanged = ReadHierarchy(first).scenes.SelectMany(static item => item.objects)
                    .Single(item => item.target == moving.target);
                Assert.Equal(PLAY_NAME, unchanged.name);
                Assert.Equal(moving.layerIndex, unchanged.layerIndex);
                Assert.Equal(historyBeforeMetadataConflict, actions.GetHistory().undoCount);

                ScriptExecutionHierarchyScene beforeCopy = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == playingScene.scene.scene
                );
                ScriptExecutionHierarchyObject source = beforeCopy.objects.Single(
                    item => item.target.persistentID == spawned.reference.persistentID
                );
                ScriptExecutionHierarchyObject rootSource = beforeCopy.objects.Single(item => item.target == moving.target);
                int rootIndex = beforeCopy.objects.Count(static item => item.parent is null);
                ScriptExecutionSceneTarget sceneTarget = beforeCopy.scene.scene;
                var placedCopy = new ScriptExecutionSceneEdit(
                    ScriptExecutionSceneEdit.CreateRequestID(COPY_SEQUENCE + 2),
                    COPY_SEQUENCE + 2,
                    ScriptExecutionSceneEditOperation.DuplicateSubtree,
                    [source.target, rootSource.target],
                    [beforeCopy.scene],
                    destination: sceneTarget,
                    subtreePlacements: [
                        new ScriptExecutionScenePlacement(sceneTarget, moving.target, 0),
                        new ScriptExecutionScenePlacement(sceneTarget, null, rootIndex)
                    ],
                    sourcePlacements:
                    [
                        new ScriptExecutionScenePlacement(sceneTarget, source.parent, source.index),
                        new ScriptExecutionScenePlacement(sceneTarget, rootSource.parent, rootSource.index)
                    ]
                );
                int historyBeforeCopy = actions.GetHistory().undoCount;
                Assert.Equal(
                    ScriptExecutionSceneEditState.Conflict,
                    Exchange(
                        first,
                        placedCopy with
                        {
                            requestID = ScriptExecutionSceneEdit.CreateRequestID(COPY_SEQUENCE),
                            sequence = COPY_SEQUENCE,
                            sourcePlacements = placedCopy.sourcePlacements.SetItem(
                                0,
                                new ScriptExecutionScenePlacement(sceneTarget, moving.target, source.index)
                            )
                        }
                    ).state
                );
                Assert.Equal(
                    ScriptExecutionSceneEditState.Conflict,
                    Exchange(
                        first,
                        placedCopy with
                        {
                            requestID = ScriptExecutionSceneEdit.CreateRequestID(COPY_SEQUENCE + 1),
                            sequence = COPY_SEQUENCE + 1,
                            subtreePlacements = placedCopy.subtreePlacements.SetItem(
                                1,
                                new ScriptExecutionScenePlacement(sceneTarget, null, beforeCopy.objects.Length + 1)
                            )
                        }
                    ).state
                );
                ScriptExecutionHierarchyScene afterConflicts = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == beforeCopy.scene.scene
                );
                Assert.Equal(beforeCopy.scene, afterConflicts.scene);
                Assert.Equal(historyBeforeCopy, actions.GetHistory().undoCount);
                PumpUntil(() => world.canSubmitSceneEdit);
                ulong beforeCopyVersion = world.sceneEditVersion;
                ScriptExecutionSceneEditReceipt copyReceipt = Exchange(first, placedCopy);
                Assert.Equal(ScriptExecutionSceneEditState.Applied, copyReceipt.state);
                ScriptExecutionSubtreeChange placed = Assert.IsType<ScriptExecutionSubtreeChange>(copyReceipt.subtreeChange);
                ScriptExecutionHierarchyScene afterCopy = ReadHierarchy(first).scenes.Single(
                    item => item.scene.scene == beforeCopy.scene.scene
                );
                Assert.Equal(placedCopy.subtreePlacements.ToArray(), placed.placements.ToArray());
                Assert.Equal(2, placed.targets.Length);
                for (int index = 0; index < placed.targets.Length; index++)
                {
                    ScriptExecutionHierarchyObject copied = afterCopy.objects.Single(item => item.target == placed.targets[index]);
                    Assert.NotEqual(placedCopy.targets[index].persistentID, copied.target.persistentID);
                    Assert.Equal(
                        (placed.placements[index].parent, placed.placements[index].index),
                        (copied.parent, copied.index)
                    );
                    ScriptExecutionHierarchyObject original = afterCopy.objects.Single(item => item.target == placedCopy.targets[index]);
                    Assert.Equal(
                        (placedCopy.sourcePlacements[index].parent, placedCopy.sourcePlacements[index].index),
                        (original.parent, original.index)
                    );
                }
                var lookup = new ScriptExecutionSceneEdit(placedCopy.requestID, 0, ScriptExecutionSceneEditOperation.Lookup, [], []);
                byte[] appliedReceipt = copyReceipt.Encode();
                PumpUntil(() => world.canSubmitSceneEdit);
                Assert.Equal(beforeCopyVersion + 1, world.sceneEditVersion);
                Assert.Equal(appliedReceipt, Exchange(first, placedCopy).Encode());
                Assert.Equal(appliedReceipt, Exchange(first, lookup).Encode());
                PumpUntil(() => world.canSubmitSceneEdit);
                ScriptExecutionSceneEdit conflictingReplay = placedCopy with { revisions = [afterCopy.scene] };
                Assert.Equal(ScriptExecutionSceneEditState.Conflict, Exchange(first, conflictingReplay).state);
                ScriptExecutionHierarchyScene afterReplay = ReadHierarchy(first)
                    .scenes.Single(item => item.scene.scene == afterCopy.scene.scene);
                Assert.Equal(beforeCopyVersion + 1, world.sceneEditVersion);
                Assert.Equal(afterCopy.scene, afterReplay.scene);
                Assert.Equal(afterCopy.objects.Select(static item => item.target), afterReplay.objects.Select(static item => item.target));

                var removePlacedCopy = new ScriptExecutionSceneEdit(
                    ScriptExecutionSceneEdit.CreateRequestID(COPY_SEQUENCE + 3),
                    COPY_SEQUENCE + 3,
                    ScriptExecutionSceneEditOperation.RemoveSubtree,
                    placed.targets,
                    [afterCopy.scene],
                    destination: afterCopy.scene.scene,
                    subtree: placed.subtree,
                    subtreePlacements: placed.placements
                );
                PumpUntil(() => world.canSubmitSceneEdit);
                Assert.Equal(ScriptExecutionSceneEditState.Applied, Exchange(first, removePlacedCopy).state);
                Assert.DoesNotContain(
                    ReadHierarchy(first).scenes.SelectMany(static scene => scene.objects),
                    item => placed.targets.Contains(item.target)
                );

                ScriptExecutionHierarchy after = ReadHierarchy(first);
                ScriptExecutionHierarchyScene updatedScene = after.scenes.Single(item => item.scene.scene == playingScene.scene.scene);
                ScriptExecutionHierarchyObject updated = Assert.Single(
                    updatedScene.objects,
                    item => item.target == moving.target
                );
                Assert.Equal(PLAY_NAME, updated.name);
                Assert.Null(updated.parent);
                Assert.NotEqual(updatedScene.scene.revision, playingScene.scene.revision);
                ScriptExecutionSceneTarget playerTransform = updated.components.Single(
                    item => item.typeName == typeof(Transform).FullName
                ).target;
                EditorObjectReference playerTransformReference = playQueries.GetComponents(player)
                    .Single(item => item.reference.persistentID == playerTransform.persistentID).reference;
                ScenePropertySnapshot playerPosition = ReadProjectedProperty(
                    playerTransformReference,
                    "localPosition",
                    """{"x":2,"y":0,"z":0}"""
                );
                const long STALE_EDIT_SEQUENCE = COPY_SEQUENCE + 4;
                var staleEdit = new ScriptExecutionSceneEdit(
                    ScriptExecutionSceneEdit.CreateRequestID(STALE_EDIT_SEQUENCE),
                    STALE_EDIT_SEQUENCE,
                    ScriptExecutionSceneEditOperation.SetProperties,
                    [],
                    [playingScene.scene],
                    properties:
                    [
                        new ScriptExecutionScenePropertyEdit(
                            playerTransform,
                            new ScriptExecutionPropertyChange(
                                "localPosition",
                                playerPosition.contracts[0].contract,
                                playerPosition.json!,
                                DEFAULT_POSITION
                            )
                        )
                    ]
                );
                ScriptExecutionSceneEditReceipt conflict = Exchange(first, staleEdit);
                Assert.Equal(ScriptExecutionSceneEditState.Conflict, conflict.state);
                Assert.True(conflict.properties.IsDefaultOrEmpty);
                Assert.Equal(playerPosition.json, world.ReadProperty(playerTransform.persistentID, "localPosition"));
                Assert.Equal(1, world.ReadState().frameCount);
                return staleEdit;
            }

            ScriptExecutionSceneEditState RemoveProjectedComponent(
                EditorObjectReference reference,
                long sequence
            ) {
                ScriptExecutionHierarchyScene captured = Assert.Single(ReadHierarchy(first).scenes);
                ScriptExecutionHierarchyObject collection = Assert.Single(
                    captured.objects,
                    item => item.target.persistentID == player.persistentID
                );
                ScriptExecutionHierarchyMember member = Assert.Single(
                    collection.components,
                    item => item.target.persistentID == reference.persistentID
                );
                return Exchange(
                    first,
                    new ScriptExecutionSceneEdit(
                        ScriptExecutionSceneEdit.CreateRequestID(sequence),
                        sequence,
                        ScriptExecutionSceneEditOperation.RemoveElement,
                        [collection.target, member.target],
                        [captured.scene with { elementRevision = captured.elementRevision }],
                        element: new ScriptExecutionSceneElementEdit(
                            ScriptExecutionSceneElementKind.Component,
                            member.typeID,
                            collection.components.IndexOf(member)
                        )
                    )
                ).state;
            }

            long ExerciseFailedElementRestore(
                ScriptExecutionHierarchyScene before,
                long sequence
            ) {
                int history = actions.GetHistory().undoCount;
                var element = new ScriptExecutionSceneElementEdit(
                    ScriptExecutionSceneElementKind.System,
                    new Guid("18a3aecf-89d6-4cb0-9017-41b9c076a03f"),
                    before.systems.Length
                );
                ScriptExecutionSceneEditReceipt addition = Submit(ScriptExecutionSceneEditOperation.AddElement, element);
                Assert.Equal(ScriptExecutionSceneEditState.Applied, addition.state);
                ScriptExecutionSceneElementChange added = Assert.IsType<ScriptExecutionSceneElementChange>(addition.elementChange);
                sequence++;
                ScriptExecutionSceneEditReceipt removal = Submit(ScriptExecutionSceneEditOperation.RemoveElement, element, added.target);
                Assert.Equal(ScriptExecutionSceneEditState.Applied, removal.state);
                ScriptExecutionSceneElementChange removed = Assert.IsType<ScriptExecutionSceneElementChange>(removal.elementChange);
                sequence++;
                Assert.Equal(
                    ScriptExecutionSceneEditState.OutcomeUnknown,
                    Submit(ScriptExecutionSceneEditOperation.RestoreElement, removed.element).state
                );
                ScriptExecutionHierarchyScene after = Assert.Single(ReadHierarchy(first).scenes);
                Assert.Equal(before.systems, after.systems.AsEnumerable());
                Assert.Equal(history, actions.GetHistory().undoCount);
                return sequence;

                ScriptExecutionSceneEditReceipt Submit(
                    ScriptExecutionSceneEditOperation operation,
                    ScriptExecutionSceneElementEdit edit,
                    ScriptExecutionSceneTarget? member = null
                ) {
                    ScriptExecutionHierarchyScene captured = Assert.Single(ReadHierarchy(first).scenes);
                    PumpUntil(() => world.canSubmitSceneEdit);
                    return Exchange(
                        first,
                        new ScriptExecutionSceneEdit(
                            ScriptExecutionSceneEdit.CreateRequestID(sequence),
                            sequence,
                            operation,
                            member is { } target ? [captured.scene.scene, target] : [captured.scene.scene],
                            [captured.scene with { elementRevision = captured.elementRevision }],
                            element: edit
                        )
                    );
                }
            }

            void ExercisePausedElementEdits()
            {
                long frame = State().frameCount;
                int baseline = actions.GetHistory().undoCount;
                int markerIndex = playQueries.GetComponents(player).Count;
                SceneObjectSnapshot capturedOwner = playQueries.FindHierarchyTarget(player)!;
                EditorObjectReference transform = playQueries.GetComponents(player)[0].reference;
                Assert.Equal(
                    EditorActionStatus.Rejected,
                    FinishAction(new EditorActionRequest(SceneActionIDs.REMOVE_COMPONENT, [transform])).status
                );
                var undo = new EditorActionRequest("editor/undo", []);
                var redo = new EditorActionRequest("editor/redo", []);
                EditorActionRequest add = actions.CreateRequest(SceneActionIDs.ADD_COMPONENT, new TypeRef(markerType), [player]);
                EditorActionResult addition = FinishAction(add);
                Assert.True(addition.succeeded, addition.message);
                EditorObjectReference addedMarker = Assert.Single(addition.objects);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedMarker) is not null);
                SceneObjectSnapshot added = playQueries.GetComponents(player)[markerIndex];
                Assert.Equal(addedMarker, added.reference);
                Assert.Equal(markerIndex, added.collectionIndex);
                Assert.Null(added.siblingIndex);
                Assert.Equal(baseline + 1, actions.GetHistory().undoCount);
                PumpUntil(() => world.canSubmitSceneEdit);
                AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.SET_COMPONENT_INDEX, 0, [addedMarker]));
                AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.RESET_COMPONENT, [addedMarker]));
                EditorActionRequest disableMarker = actions.CreateRequest(SceneActionIDs.SET_ENABLED, false, [addedMarker]);
                Assert.True(actions.Query(disableMarker).canExecute);
                FinishEdit(disableMarker);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedMarker)?.isEnabled == false);
                Assert.Equal(baseline + 2, actions.GetHistory().undoCount);
                FinishEdit(undo);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedMarker)?.isEnabled == true);
                Assert.Equal(EditorActionStatus.Conflict, FinishAction(add).status);
                Assert.Equal(baseline + 1, actions.GetHistory().undoCount);
                FinishEdit(new EditorActionRequest(SceneActionIDs.REMOVE_COMPONENT, [addedMarker]));
                PumpUntil(() => playQueries.FindHierarchyTarget(addedMarker) is null);
                Assert.Equal(baseline + 2, actions.GetHistory().undoCount);
                FinishEdit(undo);
                PumpUntil(() => playQueries.GetComponents(player).Any(item => item.typeID == markerType));
                EditorObjectReference restoredMarker = playQueries.GetComponents(player)[markerIndex].reference;
                Assert.Equal(addedMarker.persistentID, restoredMarker.persistentID);
                Assert.NotEqual(addedMarker.runtimeIdentity, restoredMarker.runtimeIdentity);
                FinishEdit(redo);
                PumpUntil(() => playQueries.FindHierarchyTarget(restoredMarker) is null);
                Assert.Equal(capturedOwner.hierarchyRevision, playQueries.FindHierarchyTarget(player)!.hierarchyRevision);
                Assert.Equal(
                    SceneEditStatus.Conflict,
                    edits!.AddComponentAsync(capturedOwner, new TypeRef(markerType)).GetAwaiter().GetResult().status
                );

                var systemType = new TypeRef(new Guid("241d3df7-3690-4c11-8a47-77c090cc5084"));
                EditorActionResult systemAddition = FinishAction(actions.CreateRequest(SceneActionIDs.ADD_SYSTEM, systemType, [playing]));
                Assert.True(systemAddition.succeeded, systemAddition.message);
                EditorObjectReference addedSystem = Assert.Single(systemAddition.objects);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedSystem) is not null && world.canSubmitSceneEdit);
                AssertPlayEditRejected(actions.CreateRequest(SceneActionIDs.SET_SYSTEM_INDEX, 0, [addedSystem]));
                AssertPlayEditRejected(new EditorActionRequest(SceneActionIDs.RESET_SYSTEM, [addedSystem]));
                EditorActionRequest disableSystem = actions.CreateRequest(SceneActionIDs.SET_ENABLED, false, [addedSystem]);
                FinishEdit(disableSystem);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedSystem)?.isEnabled == false);
                Assert.Equal(baseline + 4, actions.GetHistory().undoCount);
                FinishEdit(undo);
                PumpUntil(() => playQueries.FindHierarchyTarget(addedSystem)?.isEnabled == true);
                FinishEdit(undo);
                PumpUntil(() => playQueries.GetSystems(playing).Count == 0);
                FinishEdit(redo);
                PumpUntil(() => playQueries.GetSystems(playing).Count == 1);
                EditorObjectReference restoredSystem = Assert.Single(playQueries.GetSystems(playing)).reference;
                Assert.Equal(addedSystem.persistentID, restoredSystem.persistentID);
                Assert.NotEqual(addedSystem.runtimeIdentity, restoredSystem.runtimeIdentity);
                FinishEdit(new EditorActionRequest(SceneActionIDs.REMOVE_SYSTEM, [restoredSystem]));
                PumpUntil(() => playQueries.GetSystems(playing).Count == 0);
                Assert.Equal(baseline + 4, actions.GetHistory().undoCount);
                Assert.Equal(frame, State().frameCount);
                Assert.Empty(scene.GetSystems());
                Assert.DoesNotContain(owner.GetComponents(), item => item.GetType().Name == "Marker");
            }

            void AssertPlayEditRejected(
                EditorActionRequest request,
                EditorActionStatus status = EditorActionStatus.Rejected
            ) {
                int undoCount = actions.GetHistory().undoCount;
                Assert.False(actions.Query(request).canExecute);
                EditorActionResult result = actions.Execute(request);
                Assert.Equal(status, result.status);
                Assert.Equal(undoCount, actions.GetHistory().undoCount);
            }

            void FinishEdit(EditorActionRequest request)
            {
                EditorActionResult result = FinishAction(request);
                Assert.True(result.succeeded, result.message);
            }

            EditorActionResult FinishAction(EditorActionRequest request)
            {
                PumpUntil(() => world.canSubmitSceneEdit);
                return Finish(actions.Execute(request));
            }

            EditorActionResult Finish(EditorActionResult result)
            {
                if (result.completion is { } completion)
                {
                    PumpUntil(() => completion.IsCompleted);
                    result = completion.GetAwaiter().GetResult();
                }
                return result;
            }

            ScenePropertySnapshot ReadEditField(string name)
            {
                Task<IReadOnlyList<ScenePropertySnapshot>> read = editQueries!.ReadPropertiesAsync(editCounter);
                PumpUntil(() => read.IsCompleted);
                ScenePropertySnapshot field = read.GetAwaiter().GetResult().Single(row => row.inspection.name == name);
                Assert.True(field.json is not null, field.unavailableReason);
                return field;
            }

            ScenePropertySnapshot ReadStandaloneProperty(
                EditorObjectReference reference,
                string name
            ) {
                Task<IReadOnlyList<ScenePropertySnapshot>> read = playQueries.ReadPropertiesAsync(reference);
                PumpUntil(() => read.IsCompleted);
                Assert.Equal(ScenePropertyProjectionState.NotRequested, playQueries.GetPropertyProjectionState(reference));
                return read.GetAwaiter().GetResult().Single(row => row.inspection.name == name);
            }

            ScenePropertySnapshot ReadProjectedProperty(
                EditorObjectReference reference,
                string name,
                string value
            ) {
                propertyInterest.SetTargets([reference]);
                ScenePropertySnapshot? row = null;
                PumpUntil(() =>
                {
                    row = playQueries.GetProperties(reference).SingleOrDefault(item => item.inspection.name == name);
                    return row?.json == value;
                });
                return row!;
            }

            void SetProjectedProperty(
                ScenePropertySnapshot property,
                string json
            ) => FinishEdit(PropertyEdit(property, json));

            EditorActionRequest PropertyBatch(
                string countJson,
                string limitJson
            ) => actions.CreateRequest(
                SceneActionIDs.SET_PROPERTIES,
                new ScenePropertyAssignments { assignments = [Assign(current, countJson), Assign(limit, limitJson)] },
                [current.target]
            );

            EditorActionRequest PropertyEdit(
                ScenePropertySnapshot property,
                string json
            ) => actions.CreateRequest(SceneActionIDs.SET_PROPERTY, Assign(property, json), [property.target]);

            static ScenePropertyAssignment Assign(
                ScenePropertySnapshot property,
                string json
            ) => new()
            {
                property = property.inspection.name,
                valueContract = property.contracts[0].contract,
                expectedJson = property.json,
                json = json
            };

            void AssertRetiredProperty(ScenePropertySnapshot property)
            {
                System.Threading.Tasks.ValueTask<SceneEditResult> result = edits!.SetPropertyAsync(property, 600);
                Assert.True(result.IsCompletedSuccessfully);
                Assert.Equal(SceneEditStatus.TargetUnavailable, result.GetAwaiter().GetResult().status);
            }

            ScriptExecutionHierarchy ReadHierarchy(ScriptExecutionIdentity generation)
            {
                // The inspector can still own the channel after a paused edit has been published.
                ScriptExecutionHierarchy? snapshot = null;
                PumpUntil(() =>
                {
                    Assert.Equal(generation, world.active);
                    snapshot = world.ReadHierarchyAsync(generation).AsTask().GetAwaiter().GetResult();
                    return snapshot is not null;
                });
                return Assert.IsType<ScriptExecutionHierarchy>(snapshot);
            }

            ScriptExecutionSceneEditReceipt Exchange(
                ScriptExecutionIdentity generation,
                ScriptExecutionSceneEdit request
            ) {
                if (generation == world.active && request.operation != ScriptExecutionSceneEditOperation.Lookup)
                {
                    PumpUntil(() => world.canSubmitSceneEdit);
                }
                return world.ExchangeSceneEditAsync(generation, request).AsTask().GetAwaiter().GetResult();
            }

            AnimationControllerStatus ReadAnimator(
                float expectedSpeed,
                bool expectedRunning,
                float? previousProgress = null
            ) {
                AnimationPlaybackView? playbackView = null;
                PumpUntil(() => (
                    ReadPlayback() is { } view
                    && view.TryGetFloat(speed.id, out float actual) && actual == expectedSpeed
                    && view.TryGetBool(running.id, out bool flag) && flag == expectedRunning
                    && (!previousProgress.HasValue || view.status.transitionProgress > previousProgress.Value)
                    && (playbackView = view) is not null
                ));
                return playbackView!.status;
            }

            void SetParameter(AnimationParameter parameter)
            {
                AnimationPlaybackView? view = null;
                PumpUntil(() => (view = ReadPlayback()) is not null);
                AnimationPlaybackParameterEdit change = Assert.IsType<AnimationPlaybackParameterEdit>(view!.CreateEdit(parameter));
                FinishEdit(actions.CreateRequest("animation/set-playback-parameter", change, [view.reference]));
            }

            AnimationPlaybackView? ReadPlayback()
            {
                SceneObjectSnapshot? animatorRow = playQueries
                    .GetScenes()
                    .SelectMany(sceneRow => playQueries.GetObjects(sceneRow.reference))
                    .SingleOrDefault(row => row.reference.persistentID == owner.identity.persistentID);
                animationInterest.SetTargets(animatorRow is null ? [] : [animatorRow.reference]);
                return animatorRow is null ? null : animation!.GetPlayback(
                    playQueries,
                    animatorRow.reference,
                    animator.controller!.identity.persistentID
                );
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
                EditorActionResult until = Finish(
                    previewClient.Execute(
                        actions.CreateRequest(
                            "runtime/run-until",
                            new EditorRunUntil { property = "count", value = "3", maxFrames = 2 },
                            [component]
                        )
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

                // A Play test batch has no editor update between isolated scopes.
                Assert.True(actions.TryGetModule(out IEditorPlayTestScope? scope));
                int runs = 0;
                scope!.Run(scene, 1, _ => runs++, CancellationToken.None);
                scope.Run(scene, 2, _ => runs++, CancellationToken.None);
                Assert.Equal(2, runs);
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
                Assert.True(ticket.state == expected, ticket.status + string.Join("; ", ticket.result?.diagnostics ?? []));
            }

            EditorQueryResult ReadMonitor()
            {
                EditorQueryResult result = actions.CaptureQuery(new EditorQueryRequest("input/monitor"));
                if (result.completion is not { } pending) return result;
                PumpUntil(() => pending.IsCompleted);
                return pending.GetAwaiter().GetResult();
            }

            void Execute(string action)
            {
                EditorActionResult result = Finish(actions.Execute(new EditorActionRequest("play-mode/" + action)));
                Assert.True(result.succeeded, result.message);
            }

            EditorPlayModeSnapshot State()
            {
                EditorQueryResult result = actions.CaptureQuery(new EditorQueryRequest("play-mode/state"));
                Assert.True(result.succeeded, result.message);
                return Assert.IsType<EditorPlayModeSnapshot>(result.value);
            }

            void CheckUnavailablePick()
            {
                System.Threading.Tasks.Task<ScenePickResult> unavailablePick = playQueries.PickSceneAsync(
                    first.sessionID,
                    first.generation,
                    ScriptExecutionViewports.SCENE,
                    1,
                    1,
                    0.5f,
                    0.5f
                ).AsTask();
                PumpUntil(() => unavailablePick.IsCompleted);
                Assert.True(unavailablePick.GetAwaiter().GetResult().stale);
                Assert.Equal(1, world.acknowledgedFrame);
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

        void WriteScript(
            string increment,
            bool allowCountEdits = true,
            bool changeLimitContract = false,
            bool replaceCounter = false,
            string limitName = "limit"
        ) {
            string path = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(trace, quote: true);
            string countAttribute = allowCountEdits ? ", PlayEditable" : string.Empty;
            string changeLimit = increment == "20" ? "limit = 7;" : string.Empty;
            string counterID = replaceCounter ? "71da23bf-a0de-415d-8446-fa9632d21b67" : "bb636cb1-0401-43ec-8772-a8b86948667e";
            string limitType = changeLimitContract ? "long" : "int";
            string retireOwner = changeLimitContract ? "gameObject.scene.DestroyObject(gameObject);" : string.Empty;
            File.WriteAllText(script, $$"""
                using InnoEditor.Annotations;
                using InnoEngine.Assets;
                using InnoEngine.Input;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                using InnoEngine.Serialization;
                using InnoEngine.Settings;

                [StableTypeID("109af64a-a07e-4f84-8b86-7b06a0bce526")]
                [ProjectSettingDefinition("tests.play.setting")]
                public sealed class PlaySetting : ISerializable
                {
                    [SerializableProperty]
                    public int value { get; set; } = 17;
                }

                [StableTypeID("33da2da8-c0be-4660-aa50-947b19e4d6ea")]
                public sealed class Marker : GameBehavior
                {
                    [SerializableProperty]
                    public int created { get; set; }

                    protected override void Update()
                    {
                        if (created == 0)
                        {
                            created = 1;
                        }
                    }
                }

                [StableTypeID("241d3df7-3690-4c11-8a47-77c090cc5084")]
                public sealed class TemporarySystem : GameSystem { }

                [StableTypeID("18a3aecf-89d6-4cb0-9017-41b9c076a03f")]
                public sealed class RestoreFailureSystem : GameSystem
                {
                    [SerializableProperty]
                    public bool rejectRestoration
                    {
                        get => true;
                        set
                        {
                            if (value)
                            {
                                throw new System.InvalidOperationException("Cannot restore the captured value.");
                            }
                        }
                    }
                }

                public readonly struct DamageRange
                {
                    public DamageRange(int min, int max)
                    {
                        if (min > max) throw new System.ArgumentException("Invalid damage range.");
                        this.min = min;
                        this.max = max;
                    }

                    public int min { get; }
                    public int max { get; }
                }

                public sealed class DamageRangeConverter : SerializationConverter<DamageRange>
                {
                    public override void Write(SerializationWriter writer, DamageRange value)
                    {
                        writer.Write("min", value.min);
                        writer.Write("max", value.max);
                    }

                    public override DamageRange Read(SerializationReader reader)
                        => new DamageRange(reader.Read<int>("min"), reader.Read<int>("max"));
                }

                public readonly struct Loadout(DamageRange[] ranges, TextAsset text)
                {
                    public DamageRange[] ranges { get; } = ranges;
                    public TextAsset text { get; } = text;
                }

                public sealed class LoadoutConverter : SerializationConverter<Loadout>
                {
                    public override void Write(SerializationWriter writer, Loadout value)
                    {
                        writer.Write("ranges", value.ranges);
                        writer.Write("text", value.text);
                    }

                    public override Loadout Read(SerializationReader reader)
                        => new Loadout(reader.Read<DamageRange[]>("ranges"), reader.Read<TextAsset>("text"));
                }

                [StableTypeID("{{counterID}}")]
                public sealed class Counter : GameBehavior
                {
                    private int m_releaseCount;

                    [SerializableProperty]
                    public GameLayerMask mask { get; set; } = GameLayerMask.everything;

                    [SerializableProperty(PropertyVisibility.Hide)]
                    public int maximumDamage { get; set; } = 20;

                    [SerializableProperty]
                    public DamageRange? optionalRange { get; set; } = new DamageRange(10, 20);

                    private DamageRange m_damage = new DamageRange(10, 20);

                    [SerializableProperty, PlayEditable]
                    public DamageRange damage
                    {
                        get => m_damage;
                        set => m_damage = value.max <= maximumDamage
                            ? value
                            : throw new System.ArgumentOutOfRangeException(nameof(value));
                    }

                    [SerializableProperty, PlayEditable]
                    public Loadout loadout { get; set; } = new Loadout([], null);

                    [SerializableProperty(PropertyVisibility.Transient), PlayEditable]
                    public TextAsset temporary { get; set; } = new TextAsset("Runtime");

                    [SerializableProperty]
                    public TextAsset source { get; set; }

                    [SerializableProperty, PlayEditable]
                    public TextAsset[] notes { get; set; }

                    [SerializableProperty, PlayEditable]
                    public TextAsset note { get; set; }

                    [SerializableProperty{{countAttribute}}]
                    public int count { get; set; }

                    private {{limitType}} maximum;

                    [SerializableProperty, PlayEditable, HideIf(nameof(maximum), 4)]
                    public {{limitType}} {{limitName}}
                    {
                        get => maximum;
                        set
                        {
                            if (value == -3)
                            {
                                gameObject.scene.CreateObject("Setter side effect");
                            }
                            if (value == -2)
                            {
                                maximum = value;
                            }
                            if (value < 0 || maximum == -2)
                            {
                                throw new System.ArgumentOutOfRangeException(nameof(value));
                            }
                            maximum = System.Math.Min(value, 8);
                        }
                    }

                    [SerializableProperty]
                    public GameObject runtimeParent { get; set; }

                    [SerializableProperty]
                    public Marker currentMarker { get; set; }

                    private bool rejectCapture;

                    [SerializableProperty]
                    public int checkpoint
                    {
                        get => rejectCapture ? throw new System.FormatException("Busy") : 0;
                        set { }
                    }

                    [SerializableProperty]
                    public bool rejectRestoration
                    {
                        get => count == 3;
                        set
                        {
                            if (value)
                            {
                                throw new System.InvalidOperationException("Cannot restore the captured value.");
                            }
                        }
                    }

                    protected override void Update()
                    {
                        source ??= Assets.Load<TextAsset>(AssetPath.Project("Counter.txt"));
                        notes ??= [source];
                        {{changeLimit}}
                        rejectCapture = false;
                        count += {{increment}};
                        if (Input.snapshot.IsKeyDown(KeyCode.B))
                        {
                            count += 10;
                        }
                        if (Input.snapshot.WasKeyPressed(KeyCode.A))
                        {
                            runtimeParent = gameObject.scene.CreateObject("Runtime");
                            gameObject.transform.SetParent(runtimeParent.transform);
                            World.LoadNewSceneAdditive("Extra");
                        }
                        else if (gameObject.scene.FindObject("Runtime") is { } spawned)
                        {
                            gameObject.transform.SetParent(null);
                            runtimeParent = null;
                            gameObject.scene.DestroyObject(spawned);
                            World.UnloadActiveScene();
                            rejectCapture = true;
                        }
                        else if (count == 4)
                        {
                            currentMarker = gameObject.AddComponent<Marker>();
                            currentMarker.created = count;
                        }
                        else if (count == 5)
                        {
                            gameObject.scene.AddSystem<TemporarySystem>();
                        }
                        else if (count == 6)
                        {
                            currentMarker = null;
                            gameObject.RemoveComponent(gameObject.GetComponent<Marker>());
                        }
                        else if (count == 7)
                        {
                            gameObject.scene.RemoveSystem(gameObject.scene.GetSystems()[0]);
                        }
                        System.IO.File.WriteAllText({{path}} + ".pressed", Input.snapshot.WasKeyPressed(KeyCode.A).ToString());
                        System.IO.File.WriteAllText({{path}} + ".project", Settings.projectID.ToString());
                        InputActionState confirm = Input.actions.actions["confirm"];
                        System.IO.File.WriteAllText({{path}} + ".action", confirm.pressed.ToString());
                        if (confirm.released)
                        {
                            m_releaseCount++;
                        }
                        System.IO.File.WriteAllText({{path}} + ".release-count", m_releaseCount.ToString());
                        System.IO.File.WriteAllText({{path}}, count.ToString());
                        {{retireOwner}}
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

    [EditorPanel("tests.scene-properties", "Scene Properties", modes: EditorPanelModes.Play)]
    internal sealed class PropertyPanel : EditorContentPanel
    {
        protected override bool refreshOnSelectionChange => true;

        protected override void BuildContent(EditorContext context)
        {
            SceneQueries queries = context.modules.Get<SceneQueries>();
            if (context.queries.GetSelection().primaryReference is not { } target
                || queries.FindHierarchyTarget(target)?.kind != SceneObjectKind.Component
            ) {
                return;
            }
            ui.AddLabel("Hierarchy available");
            foreach (ScenePropertySnapshot property in queries.GetProperties(target))
            {
                string name = property.inspection.name;
                if (name is not ("count" or "limit"))
                {
                    continue;
                }
                if (property.inspection.isReadOnly)
                {
                    ui.AddLabel(name);
                    continue;
                }
                var assignment = new ScenePropertyAssignment
                {
                    property = name,
                    valueContract = property.contracts[0].contract,
                    expectedJson = property.json,
                    json = "5"
                };
                EditorActionRequest request = context.actions.CreateRequest(SceneActionIDs.SET_PROPERTY, assignment, [target]);
                ui.AddButton(name, () => context.actions.Execute(request));
            }
        }
    }

    [EditorPanel("tests.scene-edit", "Scene Edit", modes: EditorPanelModes.Edit)]
    internal sealed class EditScenePanel : EditorContentPanel
    {
        protected override void BuildContent(EditorContext context)
            => ui.AddLabel(context.modules.Get<SceneQueries>().GetAuthoringScenes().Count.ToString());
    }

    [EditorPropertyDrawer(typeof(Transform), "localPosition")]
    internal sealed class PositionDrawer : EditorPropertyDrawer
    {
        protected override bool BuildContent(
            EditorPanelContent content,
            EditorInspectorTarget target,
            string valueJson,
            Action<string> setValue
        ) {
            content.AddButton("Set position", () => setValue("""{"x":3,"y":0,"z":0}"""));
            return true;
        }
    }
}
