using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Modules.DotNet;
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
            WriteScript("1");
            using var resources = new LifetimeScope();
            using EditorProductSession product = EditorProductSession.Open(CreateOptions(project), resources);
            using var input = new EventInputSource(0);
            using var routing = new EditorViewportInputs(static _ => null);
            using IDisposable endpoint = routing.Register(
                EditorViewportInputs.GAME_VIEW,
                input.ProcessEvent,
                () => input.textInputRequest,
                () => input.connectedGamepads
            );
            var previews = new EditorPreviewOptions
            {
                inputs = routing,
                createSubsystems = static (
                    _,
                    _,
                    _
                ) => throw new InvalidOperationException("Play must not create a preview.")
            };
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
                    encodeInput = EditorExecutionInput.Encode,
                    present = static (
                        _,
                        _,
                        _,
                        _,
                        _
                    ) => throw new InvalidOperationException("This host has no renderer."),
                    readOutput = static _ => default,
                    releaseOutput = static () => {}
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
                    new TypeRef(new Guid("bb636cb1-0401-43ec-8772-a8b86948667e")),
                    new[] { EditorObjectReference.Capture(owner) }
                )
            );
            Assert.True(added.succeeded, added.message);
            Execute("enter");
            PumpUntil(() => State().state == EditorPlayModeState.Playing);
            ScriptExecutionIdentity first = world!.active!.Value;
            string activeDirectory = scripting!.lastCompilation!.outputDirectory!;
            string cache = Path.GetDirectoryName(activeDirectory)!;
            string expired = Directory.CreateDirectory(Path.Combine(cache, new string('a', 64))).FullName;
            DateTime old = DateTime.UtcNow.AddDays(-8);
            Directory.SetLastWriteTimeUtc(activeDirectory, old);
            Directory.SetLastWriteTimeUtc(expired, old);
            Assert.Equal(scene.identity.persistentID, Assert.Single(State().scenes).persistentID);
            Execute("pause");
            using EditorActionClient client = actions.CreateClient();
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 1, 640, 360);
            Assert.True(Inject(EditorRuntimeInputKind.FocusAcquire, 1).succeeded);
            Assert.True(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            Execute("step");
            Assert.Equal("1", File.ReadAllText(trace));
            Assert.Equal("True", File.ReadAllText(trace + ".pressed"));
            Execute("step");
            Assert.Equal("False", File.ReadAllText(trace + ".pressed"));
            Execute("resume");
            WriteScript("invalid +");
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Failed);
            Assert.Equal(first, world.active);
            Assert.False(Directory.Exists(expired));
            Assert.True(Directory.Exists(activeDirectory));
            long before = State().frameCount;
            Assert.True(before > 1);
            Assert.Equal(before.ToString(), File.ReadAllText(trace));
            string gate = Path.Combine(project, "Library", "IDE", "References", "projection.lock");
            string solution = Path.Combine(project, "InnoProject.sln");
            IScriptCompilationTicket queued;
            using (FileStream projection = File.Open(gate, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                File.Delete(solution);
                WriteScript("10");
                PumpUntil(() => world.active != first);
                Execute("pause");
                Assert.False(File.Exists(solution));
                Assert.Equal(EditorScriptCompilationState.Compiling, scripting!.state);
                queued = scripting.RequestCompilation();
                PumpUntil(() => queued.state == ScriptCompilationTicketState.Compiling);
            }
            PumpUntil(() => scripting!.state == EditorScriptCompilationState.Ready);
            Assert.Equal(ScriptCompilationTicketState.Succeeded, queued.state);
            Assert.True(File.Exists(solution));
            Assert.True(Directory.Exists(activeDirectory));
            Assert.Equal(first.sessionID, world.active!.Value.sessionID);
            Assert.True(world.active.Value.generation > first.generation);
            routing.ReportOutput(EditorViewportInputs.GAME_VIEW, 2, 640, 360);
            Assert.False(Inject(EditorRuntimeInputKind.KeyDown, 1).succeeded);
            long continued = State().frameCount;
            Assert.True(continued > before);
            Execute("step");
            Assert.Equal((continued + 10).ToString(), File.ReadAllText(trace));
            Assert.Equal(continued + 1, State().frameCount);
            EditorObjectReference counter = CaptureCounter(owner);
            Guid target = counter.persistentID;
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
            Assert.Equal(continued + 3, State().frameCount);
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
            Execute("exit");
            PumpUntil(() => State().state == EditorPlayModeState.Editing);
            Assert.Null(world.active);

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
                => Assert.IsType<EditorPlayModeSnapshot>(actions.CaptureQuery(new EditorQueryRequest("play-mode/state")).value);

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

        void WriteScript(string increment)
        {
            string path = Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(trace, quote: true);
            File.WriteAllText(script, $$"""
                using InnoEngine.Input;
                using InnoEngine.Reflection;
                using InnoEngine.Scene;
                using InnoEngine.Serialization;

                [StableTypeID("bb636cb1-0401-43ec-8772-a8b86948667e")]
                public sealed class Counter : GameBehavior
                {
                    [SerializableProperty]
                    public int count { get; set; }

                    protected override void Update()
                    {
                        count += {{increment}};
                        System.IO.File.WriteAllText({{path}} + ".pressed", Input.snapshot.WasKeyPressed(KeyCode.A).ToString());
                        System.IO.File.WriteAllText({{path}}, count.ToString());
                    }
                }
                """);
        }
    }

    private static EditorObjectReference CaptureCounter(GameObject owner)
        => EditorObjectReference.Capture(owner.GetComponent<GameBehavior>());

    private static EditorHostOptions CreateOptions(string project)
        => new()
    {
        projectDirectory = project,
        dotnetHost = ScriptExecutionTestHost.CreateLaunch().FileName,
        keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
        createEngineHost = ScriptExecutionTestHost.CreateHost,
        deferReloadsToFrameBoundary = true,
        executionWorker = new EditorExecutionWorkerLaunch(
            ScriptExecutionTestHost.buildID,
            directory => ScriptExecutionTestHost.CreateLaunch("--load-closure", directory)
        ),
        createScriptModuleSource = deployment => new DotNetModuleSource
        {
            artifactRootDirectory = Path.Combine(project, "Library", "Assemblies"),
            moduleName = deployment.moduleName,
            mainAssemblyPath = deployment.mainAssemblyPath,
            domain = deployment.domain,
            scope = deployment.scope,
            preloadAssemblyPaths = deployment.preloadAssemblyPaths,
            managedDependencyNames = deployment.managedDependencyNames,
            upstreamModuleNames = deployment.upstreamModuleNames,
            assemblyScopes = deployment.assemblyScopes,
            collectible = true
        }
    };
}
