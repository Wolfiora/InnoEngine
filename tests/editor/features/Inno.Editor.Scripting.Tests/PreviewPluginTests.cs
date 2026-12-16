using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage;
using Inno.Assets;
using Inno.Audio.Runtime;
using Inno.Core.Events;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Editor.Scene;
using Inno.Editor.ScriptExecution;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Plugins;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.Storage.Runtime;
using Inno.Testing.Scripting;

namespace Inno.Editor.Scripting.Tests;

public sealed class PreviewPluginTests : ScriptingPipelineFixture
{
    [Fact]
    public void InstalledPreviewPluginRetiresWorkerScenesAndReleasesCaptures()
    {
        int version = 1;
        Guid runtimeSource = Guid.NewGuid();
        Guid editorSource = Guid.NewGuid();
        Guid editorDirectory = Guid.NewGuid();
        void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "previews.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.previews", displayName = "Preview lifecycle" },
            new Dictionary<string, byte[]>
            {
                ["Assets/PreviewSystem.cs"] = Encoding.UTF8.GetBytes(version == 0 ? "invalid C# candidate" : RuntimeSource(version)),
                ["Assets/PreviewSystem.cs.imeta"] = CreateScriptSourceMeta(serialization, runtimeSource),
                ["Assets/Editor.imeta"] = serialization.Serialize(new ScriptingAssetSourceMeta
                {
                    persistentId = editorDirectory,
                    sourceKind = (int)AssetSourceKind.Directory
                }),
                ["Assets/Editor/PreviewInitializer.editor.cs"] = Encoding.UTF8.GetBytes(EditorSource(version)),
                ["Assets/Editor/PreviewInitializer.editor.cs.imeta"] = CreateScriptSourceMeta(serialization, editorSource)
            }
        );
        using var fixture = new ScriptingFixture(Install);
        bool deferActivation = false;
        Action? pendingActivation = null;
        var reloads = new EditorReloadCoordinator(activate =>
        {
            if (deferActivation)
            {
                pendingActivation = activate;
            }
            else
            {
                activate();
            }
        });
        var rendering = new PreviewRenderingHost();
        using var inputs = new EditorViewportInputs(_ => 7);
        PreviewViewportContributor.names.Clear();
        using var audio = new EditorAudioHost(
            fixture.host.types,
            fixture.assets,
            fixture.host.diagnostics,
            static () => new MutedAudioDevice()
        );
        var play = new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            applicationID = "tests.preview-play"
        };
        using var project = new PreviewExecutionProject(fixture);
        using var source = new EventInputSource(0);
        var worker = new EditorPlayExecutionOptions
        {
            createSession = project.CreateSession,
            input = new InputExecutionContext(),
            inputBackend = new InputBackend(source.CreateBackend),
            encodeInput = new EditorExecutionInput().Encode,
            releaseOutput = static () => {}
        };
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime(reloads, new EditorPreviewOptions
        {
            execution = worker,
            inputs = inputs,
            openInput = (
                viewportID,
                resources
            ) =>
            {
                EventInputSource input = resources.Own(new EventInputSource(0));
                resources.Own(inputs.Register(viewportID, input.ProcessEvent, () => input.textInputRequest));
                return new InputBackend(input.CreateBackend);
            },
            createServices = (
                _,
                backend
            ) =>
            [
                RuntimeModuleFactory.For<InputModule>(),
                RuntimeModuleFactory.For<StorageModule>(),
                worker.input,
                Assert.IsType<InputBackend>(backend),
                new TransientApplicationStorage()
            ]
        }, rendering, inputs, new EditorPlayModeLoop { execution = worker }, play, audio);
        runtime.Start();
        IEditorScriptCompilation scripting = Assert.IsAssignableFrom<IEditorScriptCompilation>(ScriptingCompilationProbe.compilation);
        ScriptCompilationResult initial = AwaitCompilation(previousResult: null);
        Assert.True(initial.success, FormatDiagnostics(initial));
        using EditorActionClient client = runtime.interactions.CreateClient();
        Assert.True(runtime.interactions.TryGetModule(out IEditorAuthoring? extension));
        using Process previous = Process.GetProcessById(extension!.authoring.processID!.Value);
        EditorObjectReference scene = Start(fixture, runtime, client);
        Assert.True(runtime.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        Assert.Equal("Tick 1", Assert.Single(previews!.Capture()).name);
        VerifyPanelOwnership(fixture, runtime, previews);
        EditorActionResult rendered = client.Execute(
            runtime.interactions.CreateRequest(
                EditorPreviewActionIDs.RENDER,
                new EditorPreviewRender { pixelWidth = 320, pixelHeight = 200 },
                [scene]
            )
        );
        Assert.True(rendered.succeeded, rendered.message);
        Assert.True(previews.TryGetOutput(Assert.Single(previews.Capture()).id, out EditorPreviewHandle output));
        Assert.Equal(320, output.pixelWidth);
        string viewportID = Assert.Single(rendering.submitted);
        Assert.Equal("Tick 1", PreviewViewportContributor.names[viewportID]);
        VerifyCapture(fixture, runtime, client, previews, rendering, scene);
        (scene, viewportID) = VerifyCaptureRetirement(fixture, runtime, client, previews, rendering, scene);
        inputs.BeginFrame();
        inputs.Report(viewportID, 1, Vector2.Zero, new Vector2(320, 200), true, true);
        inputs.CompleteFrame();
        inputs.ProcessEvent(new KeyPressedEvent(7, KeyCode.A));
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [scene])).succeeded);
        Assert.Equal("Key 1", Assert.Single(previews.Capture()).name);
        inputs.ReleaseFocus(viewportID);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [scene])).succeeded);
        Assert.Equal("Tick 1", Assert.Single(previews.Capture()).name);
        version = 0;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult failed = AwaitCompilation(initial);
        Assert.False(failed.success);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [scene])).succeeded);
        Assert.Equal("Tick 1", Assert.Single(previews.Capture()).name);
        Assert.DoesNotContain(viewportID, rendering.released);
        EditorPreviewSnapshot beforeReload = Assert.Single(previews.Capture());
        version = 2;
        deferActivation = true;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        PumpEditorUntil(fixture, runtime, () => pendingActivation is not null, () => scripting.progress.status);
        var retirementBarrier = new TaskCompletionSource();
        rendering.holdReadback = retirementBarrier;
        string retiredPath = Path.Combine(fixture.projectRoot, "Library", "retired.png");
        EditorActionResult retiringCapture = client.Execute(
            runtime.interactions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = retiredPath },
                [scene]
            )
        );
        Task<EditorActionResult> retired = Assert.IsAssignableFrom<Task<EditorActionResult>>(retiringCapture.completion);
        deferActivation = false;
        Assert.IsType<Action>(pendingActivation)();
        pendingActivation = null;
        ScriptCompilationResult updated = AwaitCompilation(failed);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.Equal(EditorScriptCompilationState.Ready, scripting.state);
        Assert.True(Assert.Single(previews.Capture()).retiring);
        Assert.DoesNotContain(viewportID, rendering.released);
        retirementBarrier.SetResult();
        PumpEditorUntil(fixture, runtime, () => previews.Capture().Count == 0, () => "Waiting for preview readback retirement");
        VerifyCaptureOutcome(retired, EditorActionStatus.TargetUnavailable);
        Assert.False(File.Exists(retiredPath));
        Assert.True(previous.WaitForExit(10_000));
        Assert.NotEqual(previous.Id, extension.authoring.processID);
        Assert.Empty(previews.Capture());
        Assert.Contains(viewportID, rendering.released);
        Assert.False(inputs.Contains(viewportID));
        Assert.Equal(
            EditorActionStatus.TargetUnavailable,
            client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [scene])).status
        );
        PumpEditorUntil(fixture, runtime, () => previews.Capture().Count == 1, () => "Waiting for the new preview generation");
        EditorPreviewSnapshot restored = Assert.Single(previews.Capture());
        Assert.Equal(beforeReload.id, restored.id);
        Assert.Equal(beforeReload.randomSeed, restored.randomSeed);
        Assert.Equal(beforeReload.paused, restored.paused);
        Assert.NotEqual(scene, restored.scene);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [restored.scene])).succeeded);
        Assert.Equal("Tick 2", Assert.Single(previews.Capture()).name);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, [restored.scene])).succeeded);
        VerifyOrdinaryPlayRetirement(fixture, runtime, client, previews);

        ScriptCompilationResult AwaitCompilation(ScriptCompilationResult? previousResult)
        {
            PumpEditorUntil(
                fixture,
                runtime,
                () => (
                    scripting.lastCompilation is not null
                    && !ReferenceEquals(scripting.lastCompilation, previousResult)
                    && scripting.state is EditorScriptCompilationState.Ready or EditorScriptCompilationState.Failed
                ),
                () => scripting.progress.status,
                timeoutMilliseconds: previousResult is null ? 30_000 : 15_000
            );
            return Assert.IsType<ScriptCompilationResult>(scripting.lastCompilation);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference VerifyPublishedCapture(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client,
        IEditorPreviewSessions previews,
        PreviewRenderingHost rendering,
        EditorObjectReference scene
    ) {
        string path = Path.Combine(fixture.projectRoot, "Library", "Captures", "preview.png");
        Assert.Equal(
            EditorActionStatus.InvalidArguments,
            client.Execute(
                runtime.interactions.CreateRequest(
                    EditorPreviewActionIDs.CAPTURE,
                    new EditorPreviewCapture { path = "preview.png" },
                    [scene]
                )
            ).status
        );
        using (EditorActionClient other = runtime.interactions.CreateClient())
        {
            Assert.Equal(
                EditorActionStatus.Conflict,
                other.Execute(
                    runtime.interactions.CreateRequest(EditorPreviewActionIDs.CAPTURE, new EditorPreviewCapture { path = path }, [scene])
                ).status
            );
        }
        using var publishCancellation = new CancellationTokenSource();
        EditorActionResult captured = client.Execute(
            runtime.interactions.CreateRequest(EditorPreviewActionIDs.CAPTURE, new EditorPreviewCapture { path = path }, [scene]),
            publishCancellation.Token
        );
        Assert.Equal(EditorActionStatus.Running, captured.status);
        Task<EditorActionResult> completion = Assert.IsAssignableFrom<Task<EditorActionResult>>(captured.completion);
        rendering.readiness = RenderTargetArtifactStatus.Pending;
        for (int frame = 0; frame < 5; frame++)
        {
            runtime.Update(new EditorFrame());
        }
        Assert.False(completion.IsCompleted);
        Assert.Equal(EditorPreviewCaptureState.Pending, Assert.Single(previews.Capture()).captureState);
        rendering.readiness = RenderTargetArtifactStatus.Ready;
        PumpEditorUntil(fixture, runtime, () => completion.IsCompleted, () => "Waiting for published capture");
        Assert.True(completion.IsCompletedSuccessfully);
        EditorActionResult completed = completion.Result;
        Assert.True(completed.succeeded, completed.message);
        Assert.Equal(path, completed.values["path"]);
        Assert.Equal("image/png", completed.values["mimeType"]);
        Assert.Equal("320", completed.values["width"]);
        Assert.Equal("200", completed.values["height"]);
        EditorPreviewSnapshot snapshot = Assert.Single(previews.Capture());
        Assert.Equal(EditorPreviewCaptureState.Completed, snapshot.captureState);
        Assert.Equal(path, snapshot.capturePath);
        Assert.Null(snapshot.captureFailure);
        byte[] png = File.ReadAllBytes(path);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], png[..8]);
        Assert.Equal(320, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(200, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82 }, png[^12..]);
        Assert.Equal("1", completed.values["outputGeneration"]);
        Assert.Equal("42", completed.values["frame"]);
        EditorActionArtifact artifact = Assert.IsType<EditorActionArtifact>(completed.artifact);
        Assert.Equal(png, artifact.bytes.ToArray());
        publishCancellation.Cancel();
        runtime.Update(new EditorFrame());
        VerifyCaptureOutcome(completion, EditorActionStatus.Succeeded);
        Assert.Equal(png, File.ReadAllBytes(path));
        rendering.readiness = RenderTargetArtifactStatus.Pending;
        VerifyCaptureHandoff(fixture, runtime, client, scene, path, artifact);
        rendering.readiness = RenderTargetArtifactStatus.Ready;
        return new WeakReference(artifact);
    }

    private static void VerifyCaptureHandoff(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client,
        EditorObjectReference scene,
        string path,
        EditorActionArtifact artifact
    ) {
        IEditorInteractionHost actions = runtime.interactions;
        Assert.True(Render(client, scene, 4096, 4096).succeeded);
        EditorActionRequest capture = Capture(scene);
        Assert.Equal(EditorActionStatus.Unavailable, client.Execute(capture).status);
        EditorActionArtifact owned = Assert.IsType<EditorActionArtifact>(artifact.TakeBufferedBytes());
        Assert.Equal(File.ReadAllBytes(path), owned.bytes.ToArray());
        Assert.True(artifact.bytes.IsEmpty);
        Assert.Null(artifact.TakeBufferedBytes());

        using var cancellation = new CancellationTokenSource();
        EditorActionResult pending = client.Execute(capture, cancellation.Token);
        Assert.Equal(EditorActionStatus.Running, pending.status);
        EditorObjectReference source;
        using (fixture.editorSession.EnterExecutionScope())
        {
            source = EditorObjectReference.Capture(Assert.IsType<GameScene>(SceneManager.activeScene));
        }
        EditorObjectReference sameClient = Start(client, source);
        Assert.Equal(EditorActionStatus.Unavailable, client.Execute(Capture(sameClient)).status);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, [sameClient])).succeeded);
        using (EditorActionClient other = actions.CreateClient())
        {
            EditorObjectReference competing = Start(other, source);
            Assert.True(Render(other, competing, 320, 200).succeeded);
            Assert.Equal(EditorActionStatus.Running, other.Execute(Capture(competing)).status);
        }
        cancellation.Cancel();
        PumpEditorUntil(fixture, runtime, () => pending.completion!.IsCompleted, () => "Waiting for capture cancellation");
        VerifyCaptureOutcome(Assert.IsAssignableFrom<Task<EditorActionResult>>(pending.completion), EditorActionStatus.Canceled);
        Assert.True(Render(client, scene, 320, 200).succeeded);

        EditorObjectReference Start(
            EditorActionClient owner,
            EditorObjectReference target
        ) {
            EditorActionResult started = owner.Execute(
                actions.CreateRequest(EditorPreviewActionIDs.START, new EditorPreviewStart { paused = true }, [target])
            );
            if (started.completion is { } completion)
            {
                PumpEditorUntil(fixture, runtime, () => completion.IsCompleted, () => "Waiting for an additional preview");
                started = completion.GetAwaiter().GetResult();
            }
            Assert.True(started.succeeded, started.message);
            return Assert.Single(started.objects);
        }

        EditorActionResult Render(
            EditorActionClient owner,
            EditorObjectReference target,
            int width,
            int height
        ) => owner.Execute(
            actions.CreateRequest(
                EditorPreviewActionIDs.RENDER,
                new EditorPreviewRender { pixelWidth = width, pixelHeight = height },
                [target]
            )
        );

        EditorActionRequest Capture(EditorObjectReference target)
            => actions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = path },
                [target]
            );
    }

    private static void VerifyCapture(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client,
        IEditorPreviewSessions previews,
        PreviewRenderingHost rendering,
        EditorObjectReference scene
    ) {
        WeakReference artifact = VerifyPublishedCapture(fixture, runtime, client, previews, rendering, scene);
        WeakReference pixels = Assert.IsType<WeakReference>(rendering.lastReadback);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(artifact.IsAlive);
        Assert.False(pixels.IsAlive);
        Assert.Equal(EditorPreviewCaptureState.Failed, Assert.Single(previews.Capture()).captureState);

        string canceledPath = Path.Combine(fixture.projectRoot, "Library", "Captures", "canceled.png");
        byte[] previous = [0x2A];
        File.WriteAllBytes(canceledPath, previous);
        var barrier = new TaskCompletionSource();
        CancellationToken previousReadback = rendering.readbackCancellation;
        rendering.holdReadback = barrier;
        using var cancellation = new CancellationTokenSource();
        EditorActionResult canceledCapture = client.Execute(
            runtime.interactions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = canceledPath },
                [scene]
            ),
            cancellation.Token
        );
        Task<EditorActionResult> canceled = Assert.IsAssignableFrom<Task<EditorActionResult>>(canceledCapture.completion);
        PumpEditorUntil(
            fixture,
            runtime,
            () => rendering.readbackCancellation != previousReadback,
            () => "Waiting for the held readback to begin"
        );
        Assert.True(rendering.readbackCancellation.CanBeCanceled);
        Assert.False(canceled.IsCompleted);
        cancellation.Cancel();
        runtime.Update(new EditorFrame());
        Assert.True(rendering.readbackCancellation.IsCancellationRequested);
        barrier.SetResult();
        PumpEditorUntil(fixture, runtime, () => canceled.IsCompleted, () => "Waiting for canceled capture completion");
        VerifyCaptureOutcome(canceled, EditorActionStatus.Canceled);
        Assert.Equal(previous, File.ReadAllBytes(canceledPath));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(canceledPath)!, "canceled.png*"));

        rendering.holdReadback = null;
        rendering.readiness = RenderTargetArtifactStatus.Failed;
        VerifyRejectedCapture();
        rendering.readiness = RenderTargetArtifactStatus.Ready;
        rendering.readbackFrame = 0;
        VerifyRejectedCapture();

        void VerifyRejectedCapture()
        {
            EditorActionRequest request = runtime.interactions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = canceledPath },
                [scene]
            );
            EditorActionResult rejected = client.Execute(request);
            PumpEditorUntil(
                fixture,
                runtime,
                () =>
                {
                    if (rejected.completion is not null || rejected.message != "The previous capture candidate is still retiring.")
                    {
                        return true;
                    }
                    rejected = client.Execute(request);
                    return false;
                },
                () => "Waiting for the previous capture to retire"
            );
            Task<EditorActionResult> rejectedCompletion = Assert.IsAssignableFrom<Task<EditorActionResult>>(rejected.completion);
            PumpEditorUntil(fixture, runtime, () => rejectedCompletion.IsCompleted, () => "Waiting for capture rejection");
            VerifyCaptureOutcome(rejectedCompletion, EditorActionStatus.Unavailable);
            Assert.Equal(previous, File.ReadAllBytes(canceledPath));
        }
    }

    private static void VerifyCaptureOutcome(
        Task<EditorActionResult> completion,
        EditorActionStatus status
    ) {
        Assert.True(completion.IsCompletedSuccessfully);
        Assert.True(status == completion.Result.status, $"{completion.Result.status} instead of {status}. {completion.Result.message}");
    }

    private static (EditorObjectReference scene, string viewportID) VerifyCaptureRetirement(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client,
        IEditorPreviewSessions previews,
        PreviewRenderingHost rendering,
        EditorObjectReference scene
    ) {
        string path = Path.Combine(fixture.projectRoot, "Library", "Captures", "retiring-readback.png");
        var barrier = new TaskCompletionSource();
        CancellationToken previousReadback = rendering.readbackCancellation;
        rendering.holdReadback = barrier;
        EditorActionResult capture = client.Execute(
            runtime.interactions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = path },
                [scene]
            )
        );
        Task<EditorActionResult> completion = Assert.IsAssignableFrom<Task<EditorActionResult>>(capture.completion);
        PumpEditorUntil(
            fixture,
            runtime,
            () => rendering.readbackCancellation != previousReadback,
            () => "Waiting for the held readback to begin"
        );
        Assert.False(completion.IsCompleted);
        Assert.True(rendering.readbackCancellation.CanBeCanceled);
        string retiringViewportID = "inno.editor.preview." + Assert.Single(previews.Capture()).id.ToString("N");

        EditorActionResult stopped = client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STOP, [scene]));
        Assert.True(stopped.succeeded, stopped.message);
        Assert.True(Assert.Single(previews.Capture()).retiring);
        Assert.DoesNotContain(retiringViewportID, rendering.released);

        runtime.Update(new EditorFrame());
        Assert.DoesNotContain(retiringViewportID, rendering.released);
        barrier.SetResult();
        PumpEditorUntil(fixture, runtime, () => previews.Capture().Count == 0, () => "Waiting for stopped preview retirement");

        VerifyCaptureOutcome(completion, EditorActionStatus.TargetUnavailable);
        Assert.Empty(previews.Capture());
        Assert.Contains(retiringViewportID, rendering.released);
        rendering.holdReadback = null;
        EditorObjectReference nextScene = Start(fixture, runtime, client);
        runtime.Update(new EditorFrame());
        string nextViewportID = "inno.editor.preview." + Assert.Single(previews.Capture()).id.ToString("N");
        return (nextScene, nextViewportID);
    }

    private static void VerifyOrdinaryPlayRetirement(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client,
        IEditorPreviewSessions previews
    ) {
        IEditorInteractionHost actions = runtime.interactions;
        Assert.True(actions.TryGetModule(out IEditorAuthoring? extension));
        using Process editing = Process.GetProcessById(Assert.IsType<int>(extension!.authoring.processID));
        EditorObjectReference running = Start(fixture, runtime, client);
        Assert.Single(previews.Capture());
        Assert.True(actions.TryGetModule(out IEditorPlayMode? playMode));
        AssertEditSceneBuild();
        List<(EditorPlayModeState state, int previews)> previewsAtTransition = [];
        using IDisposable transitions = playMode!.ListenStateChanges(
            state => previewsAtTransition.Add((state, previews.Capture().Count))
        );
        Assert.True(client.Execute(new EditorActionRequest("play-mode/toggle", [])).succeeded);
        Assert.Equal(EditorPlayModeState.Compiling, playMode.state);
        Stopwatch elapsed = Stopwatch.StartNew();
        while (playMode.state is EditorPlayModeState.Compiling or EditorPlayModeState.Preparing
               && elapsed.Elapsed < TimeSpan.FromSeconds(30)
        ) {
            runtime.Update(new EditorFrame());
            Thread.Sleep(5);
        }
        Assert.True(playMode.state == EditorPlayModeState.Playing, playMode.lastFailure ?? playMode.state.ToString());
        Assert.Equal(editing.Id, extension.authoring.processID);
        Assert.False(editing.HasExited);
        Assert.Equal(
            [
                (EditorPlayModeState.Compiling, 1),
                (EditorPlayModeState.Preparing, 0),
                (EditorPlayModeState.Playing, 0)
            ],
            previewsAtTransition
        );
        Assert.Empty(previews.Capture());
        Assert.Equal(
            EditorActionStatus.TargetUnavailable,
            client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [running])).status
        );
        Assert.True(client.Execute(new EditorActionRequest("play-mode/toggle", [])).succeeded);
        for (int frame = 0; frame < 8 && playMode.state != EditorPlayModeState.Editing; frame++)
        {
            runtime.Update(new EditorFrame());
        }
        Assert.Equal(EditorPlayModeState.Editing, playMode.state);
        Assert.Equal(editing.Id, extension.authoring.processID);
        Assert.False(editing.HasExited);
        AssertEditSceneBuild();
        EditorObjectReference restarted = Start(fixture, runtime, client);
        Assert.Equal("Tick 2", Assert.Single(previews.Capture()).name);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, [restarted])).succeeded);

        void AssertEditSceneBuild()
        {
            Assert.Equal(EditorPlayModeState.Editing, playMode!.state);
            Assert.True(actions.TryGetModule(out IEditorGameScenePresentation? scenes));
            Assert.True(actions.TryGetModule(out EditorRenderingModule? renderer));
            int before = EditSceneContributor.builds;
            renderer!.SetContentScope("scene-view", scenes!.Capture());
            Assert.True(renderer.TrySubmit(new EditorViewportKindID("inno.editor.viewport.scene"), "scene-view", 320, 200, out _));
            Assert.Equal(before + 1, EditSceneContributor.builds);
            renderer.Release("scene-view");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void VerifyPanelOwnership(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        IEditorPreviewSessions previews
    ) {
        using IDisposable execution = fixture.editorSession.EnterExecutionScope();
        GameScene source = SceneManager.LoadNewSceneAdditive("Panel source");
        AttachSystem(source, runtime.interactions);
        runtime.interactions.SetSelection(source);
        Assert.True(runtime.interactions.For("editor/global").Execute("editor/open-panel", "tests.preview-panel").succeeded);
        runtime.Update(new EditorFrame());
        Assert.Equal(2, previews.Capture().Count);
        Assert.True(runtime.interactions.For("editor/global").Execute("editor/close-panel", "tests.preview-panel").succeeded);
        runtime.Update(new EditorFrame());
        Assert.Single(previews.Capture());
        Assert.True(runtime.interactions.For("editor/global").Execute("editor/open-panel", "tests.preview-panel").succeeded);
        runtime.Update(new EditorFrame());
        Assert.Equal(2, previews.Capture().Count);
        Assert.True(runtime.interactions.For("editor/global").Execute("editor/close-panel", "tests.preview-panel").succeeded);
        runtime.Update(new EditorFrame());
        Assert.Single(previews.Capture());
        Assert.Equal("Panel source", source.name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static EditorObjectReference Start(
        ScriptingFixture fixture,
        EditorInteractionRuntime runtime,
        EditorActionClient client
    ) {
        IEditorInteractionHost actions = runtime.interactions;
        GameScene source;
        using (fixture.editorSession.EnterExecutionScope())
        {
            source = SceneManager.LoadNewScene("Editing");
            AttachSystem(source, actions);
        }
        EditorActionResult created = client.Execute(
            actions.CreateRequest(EditorPreviewActionIDs.START, new EditorPreviewStart
            {
                initializer = Guid.Parse("f61e6c39-46c4-4e14-9f5a-8ad58fb817bb"),
                paused = true
            }, [EditorObjectReference.Capture(source)])
        );
        if (created.completion is { } completion)
        {
            PumpEditorUntil(fixture, runtime, () => completion.IsCompleted, () => "Waiting for the preview worker");
            created = completion.GetAwaiter().GetResult();
        }
        Assert.True(created.succeeded, created.message);
        Assert.True(client.Execute(new EditorActionRequest(EditorPreviewActionIDs.STEP, created.objects)).succeeded);
        return Assert.Single(created.objects);
    }

    private static void AttachSystem(
        GameScene source,
        IEditorInteractionHost actions
    ) {
        Assert.True(actions.TryGetModule(out IEditorAuthoring? extension));
        AuthoringType type = Assert.Single(extension!.authoring.manifest!.types, item => item.name == "PreviewSystem");
        source.AttachSerializedSystem(new TypeRef(type.id), type.name, type.defaults);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => assembly.GetType(type.name) is not null);
    }

    private static string RuntimeSource(int version) => $$"""
        using InnoEngine.Input;
        using InnoEngine.Runtime;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;

        [RuntimeModule("preview.broken", order = -100)]
        public sealed class Broken : RuntimeModule
        {
            private int m_attempts;
            internal static bool attempted;
            internal static bool repeated;
            protected override void OnUpdate(RuntimeContext context)
            {
                attempted = true;
                repeated |= ++m_attempts > 1;
                throw new System.InvalidOperationException("Preview service failure");
            }
        }

        [RuntimeModule("preview.consumer", order = -99)]
        public sealed class Consumer : RuntimeModule
        {
            internal static bool updated;
            protected override void OnStart(RuntimeContext context) => context.modules.Get<Broken>();
            protected override void OnUpdate(RuntimeContext context) => updated = true;
        }

        [StableTypeID("3aa0522b-c5f2-4799-a15f-caa633b098b2")]
        public sealed class PreviewSystem : GameSystem
        {
            protected override void OnUpdate()
            {
                if (!Broken.attempted || Broken.repeated || Consumer.updated)
                {
                    scene.name = "Fault isolation failed";
                    return;
                }
                scene.name = Input.snapshot.IsKeyDown(KeyCode.A) ? "Key {{version}}" : "Tick {{version}}";
            }
        }
        """;

    private static string EditorSource(int version) => $$"""
        using System;
        using InnoEditor.Authoring;
        using InnoEditor.PlayMode;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;

        [StableTypeID("f61e6c39-46c4-4e14-9f5a-8ad58fb817bb")]
        public sealed class PreviewInitializer : EditorPreviewInitializer
        {
            protected override void Initialize(GameScene scene, ReadOnlyMemory<byte> initialState)
                => scene.name = "Preview {{version}}";
        }

        public sealed class PreviewPanel : IAuthoringPanel
        {
            public AuthoringPanel panel => new(
                "tests.preview-panel",
                "Preview",
                false,
                [],
                preview: new AuthoringPreview(Guid.Empty, [], true)
            );
        }
        """;
}
