using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Presentation;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Editor.Application;
using Inno.Editor.Automation;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Rendering;
using Inno.Platform;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void InteractionRetirementDrainsReadbackRetirementWithoutBusinessUpdate()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false);

    [Fact]
    public void InteractionRetirementClosesFailedBusinessFrameBeforeReadbackRetirement()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false, failOrdinaryEndFrame: true);

    [Fact]
    public void DisconnectedClientPreviewRetirementRetriesWhileAnotherClientIsServed()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false, disconnectOwnerClient: true);

    [Fact]
    public void DisconnectedPipeClientRetiresPreviewReadbackWhileAnotherClientIsServed()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false, disconnectOwnerPipe: true);

    [Fact]
    public void PreviewCapturePipeReturnsAndReplaysThePublishedPng()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false, completePipeCapture: true);

    [Fact]
    public void PreviewOutputGenerationSurvivesPresentationRegistrationFailure()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: true);

    [Fact]
    public void ColdTexturePreviewIsPreparedOnlyInsideTheRenderFrame()
        => RunCaptureRetirementTest(failFirstPresentationRegistration: false, prepareColdTexture: true);

    private void RunCaptureRetirementTest(
        bool failFirstPresentationRegistration,
        bool failOrdinaryEndFrame = false,
        bool disconnectOwnerClient = false,
        bool disconnectOwnerPipe = false,
        bool completePipeCapture = false,
        bool prepareColdTexture = false
    ) {
        var device = new ControlledReadbackRenderDevice { completeReadback = completePipeCapture };
        var viewportInputs = new EditorViewportInputs(_ => 7);
        InteractionFixture? host = null;
        EditorActionClient? client = null;
        EditorAutomationServer? server = null;
        Exception? scenarioFailure = Record.Exception(
            () => RunCaptureRetirementScenario(
                device,
                viewportInputs,
                value => host = value,
                value => client = value,
                value => server = value,
                failFirstPresentationRegistration,
                failOrdinaryEndFrame,
                disconnectOwnerClient,
                disconnectOwnerPipe || completePipeCapture,
                prepareColdTexture
            )
        );
        List<Exception> failures = [];
        if (scenarioFailure is not null)
        {
            failures.Add(scenarioFailure);
        }
        if (server is not null)
        {
            CaptureCleanup(() => RetireCaptureTransport(server, failures), failures);
        }
        if (host is not null)
        {
            CaptureCleanup(host.Dispose, failures);
        }
        if (client is not null)
        {
            CaptureCleanup(client.Dispose, failures);
        }
        CaptureCleanup(viewportInputs.Dispose, failures);
        if (failures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(failures[0]).Throw();
        }
        if (failures.Count > 1)
        {
            throw new AggregateException("Preview capture and cleanup both failed.", failures);
        }
    }

    private void RunCaptureRetirementScenario(
        ControlledReadbackRenderDevice device,
        EditorViewportInputs viewportInputs,
        Action<InteractionFixture> registerHost,
        Action<EditorActionClient> registerClient,
        Action<EditorAutomationServer> registerServer,
        bool failFirstPresentationRegistration,
        bool failOrdinaryEndFrame,
        bool disconnectOwnerClient,
        bool disconnectOwnerPipe,
        bool prepareColdTexture
    ) {
        RenderRuntime? runtime = null;
        EditorRenderingHostService? renderingHost = null;
        FailOncePresentationContext? presentation = null;
        EditorAutomationServer? server = null;
        long frameIndex = 0;
        int businessFrameCount = 0;
        bool activeBusinessFrameDrainRejected = false;
        EditorHostOptions defaults = CreateOptions();
        var options = new EditorHostOptions
        {
            projectDirectory = defaults.projectDirectory,
            dotnetHost = defaults.dotnetHost,
            keyboard = defaults.keyboard,
            createEngineHost = defaults.createEngineHost,
            createScriptModuleSource = defaults.createScriptModuleSource,
            composeServices = composition =>
            {
                DiagnosticReporter diagnostics = composition.resources.Own(
                    composition.engine.diagnostics.CreateReporter(
                        new DiagnosticSource("tests.editor.capture", "Capture")
                    )
                );
                EditorRenderTargetArtifactProvider artifacts = composition.resources.Own(
                    new EditorRenderTargetArtifactProvider(
                        composition.project.assets,
                        composition.engine.serialization,
                        composition.engine.types,
                        new ShaderCompiler(new UnusedShaderToolchain()),
                        new UnusedTextureCompiler(),
                        diagnostics
                    )
                );
                EditorViewportInputs inputs = viewportInputs;
                IRenderTargetArtifactProvider runtimeArtifacts = prepareColdTexture ? new ReadyTextureArtifacts() : artifacts;
                var renderRuntime = new RenderRuntime(
                    composition.engine.types,
                    composition.resources.Own(device),
                    diagnostics,
                    targetArtifacts: runtimeArtifacts
                );
                RenderRuntime rendering = composition.resources.Own(renderRuntime);
                runtime = rendering;
                if (failFirstPresentationRegistration)
                {
                    presentation = composition.resources.Own(new FailOncePresentationContext());
                }
                EditorRenderingHostService service = composition.resources.Own(
                    new EditorRenderingHostService(rendering, presentation, artifacts, composition.reloads, inputs)
                );
                renderingHost = service;
                return [service];
            },
            deferReloadsToFrameBoundary = true
        };
        InteractionFixture host = OpenInteractions(
            options,
            (
                _,
                _
            ) => [viewportInputs, PreviewComposition(routing: viewportInputs)]
        );
        registerHost(host);

        void AdvanceFrame()
        {
            RenderRuntime rendering = runtime ?? throw new InvalidOperationException("Rendering was not composed.");
            if (!rendering.isStarted)
            {
                rendering.Attach();
            }
            var frame = new RuntimeFrame(frameIndex++, 0f, 0f, 0f, 0f, 1f, false);
            rendering.BeginFrame(frame);
            rendering.BeforeRender(frame);
            if (failOrdinaryEndFrame && !activeBusinessFrameDrainRejected)
            {
                Assert.Throws<InvalidOperationException>(rendering.DrainPendingReadbacksForShutdown);
                activeBusinessFrameDrainRejected = true;
            }
            host.Update(0f);
            _ = server?.Pump();
            rendering.AfterRender(default);
            rendering.EndFrame(default);
            businessFrameCount++;
            host.DrainFrameBoundary();
        }
        if (prepareColdTexture)
        {
            Assert.NotNull(renderingHost);
            var slot = new RenderTextureArtifactSlot("main", "source", TextureColorSpace.Srgb);
            var texture = new RenderTextureArtifactReference(Guid.NewGuid(), 1, slot);
            Assert.False(renderingHost.TryGetTextureArtifact(texture, 16, 16, out _));
            Assert.Equal(0, device.encodedTextureCount);
            AdvanceFrame();
            Assert.Equal(1, device.encodedTextureCount);
            Assert.True(renderingHost.TryGetTextureArtifact(texture, 16, 16, out EditorPreviewHandle handle));
            Assert.True(renderingHost.IsReady(handle));
            var wrongGeneration = new EditorPreviewHandle(handle.value, handle.deviceGeneration + 1, 16, 16);
            Assert.False(renderingHost.IsReady(wrongGeneration));
            Assert.False(renderingHost.Release(wrongGeneration));
            var replacement = new RenderTextureArtifactReference(texture.assetID, 2, slot);
            Assert.False(renderingHost.TryGetTextureArtifact(replacement, 16, 16, out _));
            AdvanceFrame();
            Assert.Equal(2, device.encodedTextureCount);
            Assert.False(renderingHost.IsReady(handle));
            Assert.True(renderingHost.TryGetTextureArtifact(replacement, 16, 16, out EditorPreviewHandle next));
            Assert.True(renderingHost.IsReady(next));
            Assert.True(renderingHost.Release(next));
            Assert.False(renderingHost.IsReady(next));
            return;
        }
        if (failFirstPresentationRegistration)
        {
            RunPresentationRegistrationRetry(
                AdvanceFrame,
                renderingHost ?? throw new InvalidOperationException("Rendering host was not composed."),
                presentation ?? throw new InvalidOperationException("Presentation context was not composed.")
            );
            return;
        }
        GameScene source = host.scenes.LoadNewSceneAdditive();
        source.name = "CaptureRetirement";
        string path = Path.Combine(defaults.projectDirectory, "capture.png");
        if (disconnectOwnerPipe)
        {
            var transport = new EditorAutomationServer(new EditorAutomationServerOptions
            {
                projectDirectory = host.project.projectDirectory,
                discoveryDirectory = Path.Combine(host.project.projectDirectory, "CaptureEndpoints")
            }, host.interactions);
            server = transport;
            registerServer(transport);
            RunPipeCaptureRetirement(host, transport.session, AdvanceFrame, source, device, path);
            return;
        }
        EditorActionClient client = host.interactions.CreateClient();
        registerClient(client);
        EditorActionResult started = client.Execute(
            host.interactions.CreateRequest(
                EditorPreviewActionIDs.START,
                new EditorPreviewStart { paused = true, randomSeed = 42 },
                [EditorObjectReference.Capture(source)]
            )
        );
        Assert.True(started.succeeded, started.message);
        EditorActionResult rendered = client.Execute(
            host.interactions.CreateRequest(
                EditorPreviewActionIDs.RENDER,
                new EditorPreviewRender { pixelWidth = 64, pixelHeight = 64 },
                started.objects
            )
        );
        Assert.True(rendered.succeeded, rendered.message);
        EditorActionResult capture = client.Execute(
            host.interactions.CreateRequest(
                EditorPreviewActionIDs.CAPTURE,
                new EditorPreviewCapture { path = path },
                started.objects
            )
        );
        Assert.Equal(EditorActionStatus.Running, capture.status);
        for (int frame = 0; frame < 12 && !device.readbackStarted; frame++)
        {
            AdvanceFrame();
        }
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        EditorPreviewSnapshot preview = Assert.Single(previews!.Capture());
        string previewState = $"readback={device.readbackStarted}, outputReady={preview.outputReady}, capture={preview.captureState}, renderFailure={preview.renderFailure}, captureFailure={preview.captureFailure}, frames={device.executedGraphCount}, textures={device.createdTextureCount}, cancel={device.cancelReadbackCount}, frameOpen={device.frameOpen}";
        Assert.True(preview.outputReady, previewState);
        Assert.Equal(EditorPreviewCaptureState.Pending, preview.captureState);
        Assert.True(device.readbackStarted, previewState);
        Assert.Equal(failOrdinaryEndFrame, activeBusinessFrameDrainRejected);
        if (disconnectOwnerClient)
        {
            AssertDisconnectedClientPreviewRetires(host, AdvanceFrame, client, previews, device, path);
            return;
        }
        int businessFramesBeforeDispose = businessFrameCount;
        if (failOrdinaryEndFrame)
        {
            device.failNextEndFrame = true;
            Exception? firstFailure = Record.Exception(AdvanceFrame);
            Assert.NotNull(firstFailure);
            Assert.Same(device.endFrameFailure, firstFailure);
            Assert.Equal(businessFramesBeforeDispose, businessFrameCount);
        }
        else
        {
            device.failNextEndFrame = true;
        }
        int pendingDisposeAttempts = 0;
        int beginFramesAtEndFrameFailure = failOrdinaryEndFrame ? device.beginFrameCount : 0;
        int endFramesAtEndFrameFailure = failOrdinaryEndFrame ? device.endFrameCount : 0;
        bool observedEndFrameFailure = failOrdinaryEndFrame;
        bool shutdownPrepared = false;
        bool disposed = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    if (!shutdownPrepared)
                    {
                        host.PrepareShutdown();
                        shutdownPrepared = true;
                    }
                    host.Dispose();
                    return true;
                }
                catch (Exception failure) when (RetirementPendingException.Find(failure) is not null)
                {
                    pendingDisposeAttempts++;
                    Assert.Equal(businessFramesBeforeDispose, businessFrameCount);
                    Assert.False(device.isDisposed);
                    if (!observedEndFrameFailure && device.endFrameFailure is not null)
                    {
                        List<Exception> reported = [];
                        RetirementPendingException.CollectCompletedFailures(failure, reported);
                        Assert.Contains(device.endFrameFailure, reported);
                        Assert.True(device.frameOpen);
                        observedEndFrameFailure = true;
                        beginFramesAtEndFrameFailure = device.beginFrameCount;
                        endFramesAtEndFrameFailure = device.endFrameCount;
                    }
                    if (observedEndFrameFailure && device.beginFrameCount > beginFramesAtEndFrameFailure)
                    {
                        Assert.True(device.endFrameCount > endFramesAtEndFrameFailure);
                    }
                    return false;
                }
            },
            TimeSpan.FromSeconds(15)
        );
        Assert.True(
            disposed,
            $"{previewState}, pending disposals={pendingDisposeAttempts}, observed EndFrame failure={observedEndFrameFailure}, begin frames at failure={beginFramesAtEndFrameFailure}, end frames at failure={endFramesAtEndFrameFailure}, begin frames={device.beginFrameCount}, end frames={device.endFrameCount}, cancel={device.cancelReadbackCount}, frame open={device.frameOpen}, device disposed={device.isDisposed}, end frame failure={device.endFrameFailure}"
        );
        Assert.True(observedEndFrameFailure);
        Assert.True(device.endFrameCount > endFramesAtEndFrameFailure);
        Assert.True(device.beginFrameCount > beginFramesAtEndFrameFailure);
        Assert.True(device.cancelReadbackCount > 0);
        Assert.True(device.endFrameCount >= 2);
        Assert.NotNull(device.endFrameFailure);
        Assert.True(device.beginFrameCount > businessFramesBeforeDispose);
        Assert.Equal(businessFramesBeforeDispose, businessFrameCount);
        Assert.True(device.destroyedCaptureTextures > 0);
        Assert.True(device.isDisposed);
        Assert.False(device.frameOpen);
        Assert.False(File.Exists(path));
    }

    private static void AssertDisconnectedClientPreviewRetires(
        InteractionFixture host,
        Action advanceFrame,
        EditorActionClient owner,
        IEditorPreviewSessions previews,
        ControlledReadbackRenderDevice device,
        string capturePath
    ) {
        using EditorActionClient other = host.interactions.CreateClient();
        GameScene otherSource = host.scenes.LoadNewSceneAdditive();
        otherSource.name = "IndependentClient";
        EditorActionResult otherStarted = other.Execute(
            host.interactions.CreateRequest(
                EditorPreviewActionIDs.START,
                new EditorPreviewStart { paused = true, randomSeed = 7 },
                [EditorObjectReference.Capture(otherSource)]
            )
        );
        Assert.True(otherStarted.succeeded, otherStarted.message);
        Assert.NotNull(RetirementPendingException.Find(Assert.ThrowsAny<Exception>(owner.Dispose)));
        Assert.Equal(0, device.destroyedCaptureTextures);
        EditorActionResult servedWhilePending = other.Execute(
            new EditorActionRequest(EditorPreviewActionIDs.STEP, otherStarted.objects)
        );
        Assert.True(servedWhilePending.succeeded, servedWhilePending.message);
        bool retired = SpinWait.SpinUntil(
            () =>
            {
                advanceFrame();
                try
                {
                    owner.Dispose();
                }
                catch (Exception pending) when (RetirementPendingException.Find(pending) is not null)
                {
                    return false;
                }
                return device.destroyedCaptureTextures > 0 && previews.Capture().Count() == 1;
            },
            TimeSpan.FromSeconds(15)
        );
        Assert.True(
            retired,
            $"cancel={device.cancelReadbackCount}, destroyed capture textures={device.destroyedCaptureTextures}, previews={previews.Capture().Count()}"
        );
        EditorActionResult servedAfterRetirement = other.Execute(
            new EditorActionRequest(EditorPreviewActionIDs.STEP, otherStarted.objects)
        );
        Assert.True(servedAfterRetirement.succeeded, servedAfterRetirement.message);
        Assert.True(device.cancelReadbackCount > 0);
        Assert.False(File.Exists(capturePath));
        owner.Dispose();
    }

    private static void RunPipeCaptureRetirement(
        InteractionFixture host,
        EditorAutomationSession session,
        Action advanceFrame,
        GameScene source,
        ControlledReadbackRenderDevice device,
        string capturePath
    ) {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = PumpReply(EditorAutomationClient.ConnectAsync(session, budget.Token));
        using EditorAutomationClient other = PumpReply(EditorAutomationClient.ConnectAsync(session, budget.Token));
        EditorAutomationResponse started = PumpReply(
            ExecuteAsync(
                EditorPreviewActionIDs.START,
                new { paused = true, randomSeed = 42 },
                EditorAutomationTarget.Capture(EditorObjectReference.Capture(source), session.sessionID)
            )
        );
        Assert.True(started.status == "Succeeded", started.message);
        EditorAutomationTarget previewTarget = started.data!.Value.GetProperty("objects")[0].Deserialize<EditorAutomationTarget>()!;
        int size = device.completeReadback ? 512 : 64;
        EditorAutomationResponse rendered = PumpReply(
            ExecuteAsync(EditorPreviewActionIDs.RENDER, new { pixelWidth = size, pixelHeight = size }, previewTarget)
        );
        Assert.True(rendered.status == "Succeeded", rendered.message);
        Assert.True(host.interactions.TryGetModule(out IEditorPreviewSessions? previews));
        if (device.completeReadback)
        {
            Guid captureID = Guid.NewGuid();
            EditorAutomationResponse capture = PumpReply(
                ExecuteAsync(EditorPreviewActionIDs.CAPTURE, new { path = capturePath }, previewTarget, captureID)
            );
            Assert.Equal("Succeeded", capture.status);
            EditorAutomationArtifact artifact = Assert.IsType<EditorAutomationArtifact>(capture.artifact);
            Assert.IsType<EditorAutomationArtifactDisposition.InlineAvailable>(artifact.disposition);
            byte[] png = File.ReadAllBytes(capturePath);
            Assert.True(png.Length > 256 * 1024);
            Assert.Equal(png.Length, artifact.byteCount);
            Assert.Equal(png, Convert.FromBase64String(Assert.IsType<string>(artifact.base64)));
            Assert.Equal(EditorPreviewCaptureState.Completed, Assert.Single(previews!.Capture()).captureState);
            EditorAutomationResponse replay = PumpReply(
                owner.SendAsync(new EditorAutomationRequest
                {
                    requestID = Guid.NewGuid(),
                    sessionID = session.sessionID,
                    operation = "result",
                    resultRequestID = captureID
                }, budget.Token)
            );
            Assert.Equal("Succeeded", replay.status);
            Assert.Equal(artifact.base64, replay.artifact?.base64);
            return;
        }
        device.holdReadbackRetirement = true;
        try
        {
            Task<EditorAutomationResponse> capture = ExecuteAsync(
                EditorPreviewActionIDs.CAPTURE,
                new { path = capturePath },
                previewTarget
            );
            PumpUntil(() => device.readbackStarted || capture.IsCompleted, "Preview capture did not reach the device.");
            if (capture.IsCompleted)
            {
                Assert.Fail($"Capture exited before disconnect: {capture.GetAwaiter().GetResult().message}");
            }
            EditorPreviewSnapshot preview = Assert.Single(previews!.Capture());
            Assert.True(preview.outputReady);
            Assert.Equal(EditorPreviewCaptureState.Pending, preview.captureState);

            owner.Dispose();
            PumpUntil(() => device.cancelReadbackCount > 0, "Disconnect did not request readback cancellation.");
            EditorAutomationResponse reply = PumpReply(
                other.SendAsync(new EditorAutomationRequest
                {
                    requestID = Guid.NewGuid(),
                    sessionID = session.sessionID,
                    operation = "actions"
                }, budget.Token)
            );
            Assert.True(reply.status == "Succeeded", reply.message);
            Assert.True(Assert.Single(previews.Capture()).retiring);
            Assert.Equal(0, device.destroyedCaptureTextures);

            PumpUntil(() => capture.IsCompleted, "The disconnected pipe exchange did not end.");
            Exception? disconnect = Record.Exception(() => capture.GetAwaiter().GetResult());
            Assert.True(disconnect is IOException or ObjectDisposedException or OperationCanceledException, disconnect?.ToString());
            Assert.False(budget.IsCancellationRequested);
        }
        finally
        {
            device.holdReadbackRetirement = false;
        }
        PumpUntil(
            () => device.destroyedCaptureTextures > 0 && previews!.Capture().Count == 0,
            "Preview and capture textures were not released after readback retirement."
        );
        Assert.False(File.Exists(capturePath));

        Task<EditorAutomationResponse> ExecuteAsync(
            string action,
            object arguments,
            EditorAutomationTarget target,
            Guid? requestID = null
        ) => owner.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = requestID ?? Guid.NewGuid(),
            operation = "execute",
            action = action,
            arguments = JsonSerializer.SerializeToElement(arguments),
            targets = [target]
        }, budget.Token);

        T PumpReply<T>(Task<T> reply)
        {
            PumpUntil(() => reply.IsCompleted, "The automation pipe did not reply.");
            return reply.GetAwaiter().GetResult();
        }

        void PumpUntil(
            Func<bool> condition,
            string failure
        ) {
            bool completed = SpinWait.SpinUntil(
                () =>
                {
                    advanceFrame();
                    return condition();
                },
                TimeSpan.FromSeconds(10)
            );
            Assert.True(completed, failure);
        }
    }

    private static void RunPresentationRegistrationRetry(
        Action advanceFrame,
        EditorRenderingHostService renderingHost,
        FailOncePresentationContext presentation
    ) {
        advanceFrame();
        var composition = new EditorViewportComposition(
            "tests.editor.presentation-registration-retry",
            64,
            64,
            RenderTextureFormat.RGBA8,
            [
                new EditorViewportLayer(
                    "tests.editor.capture-retirement",
                    new RenderPipelineAsset { pipelineTypeId = CaptureRetirementPipeline.ID },
                    new RenderFrameData(),
                    0
                )
            ]
        );
        EditorViewportOutput firstOutput = renderingHost.Submit(composition);
        Assert.NotEqual(0UL, firstOutput.generation);
        InvalidOperationException? registrationFailure = null;
        for (int frame = 0; frame < 12 && registrationFailure is null; frame++)
        {
            advanceFrame();
            try
            {
                _ = renderingHost.Submit(composition);
            }
            catch (InvalidOperationException exception)
            {
                registrationFailure = exception;
            }
        }
        Assert.NotNull(registrationFailure);
        Assert.Equal("Transient presentation registration failure.", registrationFailure!.Message);
        Assert.Equal(1, presentation.registerCalls);
        EditorViewportOutput recoveredOutput = renderingHost.Submit(composition);
        Assert.True(recoveredOutput.isReady);
        Assert.Equal(firstOutput.generation, recoveredOutput.generation);
        advanceFrame();
        EditorViewportOutput settledOutput = renderingHost.Submit(composition);
        Assert.True(settledOutput.isReady);
        Assert.Equal(firstOutput.generation, settledOutput.generation);
        advanceFrame();
    }

    private static void RetireCaptureTransport(
        EditorAutomationServer server,
        List<Exception> failures
    ) {
        Exception? pending = null;
        bool retired = SpinWait.SpinUntil(
            () =>
            {
                try
                {
                    server.Dispose();
                    return true;
                }
                catch (Exception failure) when (RetirementPendingException.Find(failure) is not null)
                {
                    RetirementPendingException.CollectCompletedFailures(failure, failures);
                    pending = failure;
                    return false;
                }
            },
            TimeSpan.FromSeconds(15)
        );
        if (!retired)
        {
            ExceptionDispatchInfo.Capture(pending!).Throw();
        }
    }

    private static void CaptureCleanup(
        Action cleanup,
        List<Exception> failures
    ) {
        try
        {
            cleanup();
        }
        catch (Exception failure)
        {
            failures.Add(failure);
        }
    }

    private sealed class UnusedShaderToolchain : IShaderCompilerToolchain
    {
        public string implementationID => "tests.unused";
        public IReadOnlyList<string> supportedSourceLanguages => [];

        public ValueTask<ShaderStageToolResult> CompileAsync(
            ShaderStageToolRequest request,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ShaderCompileTarget CreateTarget(
            GraphicsCapabilities capabilities,
            bool optimize = true,
            bool debugInformation = false
        ) => new("tests.unused", capabilities, optimize, debugInformation);
    }

    private sealed class UnusedTextureCompiler : ITextureTargetCompiler
    {
        public ValueTask<byte[]> CompileKtxAsync(
            System.IO.Stream source,
            TextureColorSpace colorSpace,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }

    private sealed class ReadyTextureArtifacts : IRenderTargetArtifactProvider
    {
        private static readonly byte[] TEXTURE = [1];

        public ShaderDefinition ReadShaderDefinition(RenderShaderArtifact artifact) => throw new NotSupportedException();

        public RenderTargetArtifactStatus GetShaderArtifact(
            ShaderAsset shader,
            RenderShaderVariant variant,
            GraphicsCapabilities capabilities,
            out RenderShaderArtifact? artifact
        ) {
            artifact = null;
            return RenderTargetArtifactStatus.Unavailable;
        }

        public RenderTargetArtifactStatus GetTextureArtifact(
            RenderTextureArtifactReference texture,
            out ReadOnlyMemory<byte> artifact
        ) {
            artifact = TEXTURE;
            return RenderTargetArtifactStatus.Ready;
        }
    }

    private sealed class ControlledReadbackRenderDevice : RenderDevice, IRenderDevice, IRenderGraphBackend
    {
        private readonly Dictionary<PersistentTextureHandle, string> m_textures = [];
        private readonly EmptyRenderCommandEncoder m_encoder = new();
        private readonly Dictionary<PersistentTextureHandle, RenderTextureDescriptor> m_readbackTextures = [];
        private readonly RenderTextureReadbackHandle m_readback = CreateRenderTextureReadbackHandle(1, 1);
        private RenderTextureDescriptor? m_readbackDescriptor;
        private ulong m_nextTexture;
        private uint m_frame;
        private bool m_cancelRequested;
        private bool m_readbackRetired;
        private bool m_frameOpen;

        internal ControlledReadbackRenderDevice()
        {
            this.capabilities = new GraphicsCapabilities(
                GraphicsApi.noop,
                GraphicsCapability.TextureReadback | GraphicsCapability.TextureBlit,
                new GraphicsLimits(64, 4, 4096, 8),
                Enum.GetValues<RenderTextureFormat>(),
                Enum.GetValues<RenderTextureFormat>(),
                [],
                [],
                originBottomLeft: false,
                homogeneousDepth: false
            );
        }

        public GraphicsCapabilities capabilities { get; }
        public uint generation => 1;
        public RenderPresentationSize? primaryPresentationSize => null;
        public bool primaryPresentationEncodesSrgb => false;

        public void BeginFrame()
        {
            if (m_frameOpen)
            {
                throw new InvalidOperationException("A device frame is already open.");
            }
            m_frameOpen = true;
            beginFrameCount++;
            if (m_cancelRequested && !holdReadbackRetirement)
            {
                m_readbackRetired = true;
            }
        }

        public void Execute(
            CompiledRenderGraph graph,
            ulong frameIndex
        ) {
            executedGraphCount++;
            graph.Execute(this, frameIndex);
        }

        public void BeginGraph(CompiledRenderGraph graph) {}

        public RenderCommandEncoder BeginPass(CompiledRenderPass pass) => m_encoder;

        public void EndPass(CompiledRenderPass pass) {}

        public void EndGraph(CompiledRenderGraph graph) {}

        public uint EndFrame()
        {
            if (!m_frameOpen)
            {
                throw new InvalidOperationException("No device frame is open.");
            }
            endFrameCount++;
            if (failNextEndFrame)
            {
                failNextEndFrame = false;
                endFrameFailure = new InvalidOperationException("Injected shutdown frame-submit failure.");
                throw endFrameFailure;
            }
            m_frameOpen = false;
            return ++m_frame;
        }

        public void SetPrimaryPresentationSize(RenderPresentationSize? size) {}

        public void SetVerticalSync(bool enabled) {}

        public PersistentTextureHandle CreateTexture(
            RenderTextureDescriptor descriptor,
            string name
        ) {
            createdTextureCount++;
            PersistentTextureHandle handle = CreatePersistentTextureHandle(++m_nextTexture, generation);
            m_textures.Add(handle, name);
            if (completeReadback)
            {
                m_readbackTextures.Add(handle, descriptor);
            }
            return handle;
        }

        public PersistentTextureHandle CreateTexture(
            RenderTextureContainer container,
            ReadOnlySpan<byte> data,
            bool sRgb,
            string name
        ) {
            Assert.True(m_frameOpen);
            encodedTextureCount++;
            PersistentTextureHandle handle = CreatePersistentTextureHandle(++m_nextTexture, generation);
            m_textures.Add(handle, name);
            return handle;
        }

        public void UpdateTexture(
            PersistentTextureHandle texture,
            ReadOnlySpan<byte> data,
            int mipLevel = 0,
            int arrayLayer = 0
        ) {}

        public void UpdateTextureRegion(
            PersistentTextureHandle texture,
            RenderTextureRegion region,
            ReadOnlySpan<byte> data
        ) {}

        public RenderTextureReadbackHandle BeginTextureReadback(
            PersistentTextureHandle texture,
            int mipLevel = 0
        ) {
            readbackStarted = true;
            if (completeReadback)
            {
                m_readbackDescriptor = m_readbackTextures[texture];
            }
            return m_readback;
        }

        public bool TryGetTextureReadback(
            RenderTextureReadbackHandle readback,
            out RenderTextureReadbackResult? result
        ) {
            if (m_readbackDescriptor is { } descriptor)
            {
                int rowPitch = descriptor.width * 4;
                var pixels = new byte[rowPitch * descriptor.height];
                new System.Random(42).NextBytes(pixels);
                result = new RenderTextureReadbackResult(descriptor, 0, rowPitch, pixels);
                m_readbackDescriptor = null;
                return true;
            }
            result = null;
            return false;
        }

        public bool CancelTextureReadback(RenderTextureReadbackHandle readback)
        {
            _ = readback;
            cancelReadbackCount++;
            if (m_readbackRetired)
            {
                return true;
            }
            m_cancelRequested = true;
            return false;
        }

        public void DestroyTexture(PersistentTextureHandle texture)
        {
            m_readbackTextures.Remove(texture);
            if (m_textures.TryGetValue(texture, out string? name)
                && name.Contains("capture", StringComparison.OrdinalIgnoreCase)
            ) {
                destroyedCaptureTextures++;
            }
        }

        public PersistentBufferHandle CreateBuffer(
            PersistentBufferDescriptor descriptor,
            ReadOnlySpan<byte> initialData,
            string name
        ) => CreatePersistentBufferHandle(1, generation);

        public void UpdateBuffer(
            PersistentBufferHandle buffer,
            ReadOnlySpan<byte> data,
            int startElement = 0
        ) {}

        public void DestroyBuffer(PersistentBufferHandle buffer) {}

        public GraphicsPipelineHandle CreateGraphicsPipeline(
            GraphicsPipelineDescriptor descriptor,
            string name
        ) => CreateGraphicsPipelineHandle(1, generation);

        public void DestroyGraphicsPipeline(GraphicsPipelineHandle pipeline) {}

        public ComputePipelineHandle CreateComputePipeline(
            ComputePipelineDescriptor descriptor,
            string name
        ) => CreateComputePipelineHandle(1, generation);

        public void DestroyComputePipeline(ComputePipelineHandle pipeline) {}

        public void Dispose() => isDisposed = true;

        internal bool readbackStarted { get; private set; }
        internal bool completeReadback { get; init; }
        internal int destroyedCaptureTextures { get; private set; }
        internal int createdTextureCount { get; private set; }
        internal int encodedTextureCount { get; private set; }
        internal int executedGraphCount { get; private set; }
        internal int beginFrameCount { get; private set; }
        internal int endFrameCount { get; private set; }
        internal int cancelReadbackCount { get; private set; }
        internal bool holdReadbackRetirement { get; set; }
        internal bool isDisposed { get; private set; }
        internal bool frameOpen => m_frameOpen;
        internal bool failNextEndFrame { get; set; }
        internal Exception? endFrameFailure { get; private set; }
    }

    private sealed class EmptyRenderCommandEncoder : RenderCommandEncoder
    {
        public override void BindGraphicsPipeline(GraphicsPipelineHandle pipeline) {}

        public override void BindComputePipeline(ComputePipelineHandle pipeline) {}

        public override void BindTexture(
            RenderBindingID binding,
            RenderTextureHandle texture,
            RenderSamplerState sampler
        ) {}

        public override void BindTexture(
            RenderBindingID binding,
            PersistentTextureHandle texture,
            RenderSamplerState sampler
        ) {}

        public override void BindStorageTexture(
            RenderBindingID binding,
            RenderTextureHandle texture,
            int mipLevel = 0
        ) {}

        public override void BindStorageTexture(
            RenderBindingID binding,
            PersistentTextureHandle texture,
            int mipLevel = 0
        ) {}

        public override void BindBuffer(
            RenderBindingID binding,
            RenderBufferHandle buffer
        ) {}

        public override void BindBuffer(
            RenderBindingID binding,
            PersistentBufferHandle buffer
        ) {}

        public override void SetUniform(
            RenderBindingID binding,
            ReadOnlySpan<byte> value
        ) {}

        public override void SetTransform(ReadOnlySpan<float> columnMajorMatrix) {}

        public override void SetRasterState(RenderRasterState state) {}

        public override void SetStencil(RenderStencilState state) {}

        public override void SetViewport(
            int x,
            int y,
            int width,
            int height
        ) {}

        public override void SetScissor(
            int x,
            int y,
            int width,
            int height
        ) {}

        public override void BindVertexBuffer(
            RenderBufferHandle buffer,
            int firstVertex = 0
        ) {}

        public override void BindVertexBuffer(
            PersistentBufferHandle buffer,
            int firstVertex = 0
        ) {}

        public override void BindIndexBuffer(
            RenderBufferHandle buffer,
            int firstIndex = 0
        ) {}

        public override void BindIndexBuffer(
            PersistentBufferHandle buffer,
            int firstIndex = 0
        ) {}

        public override void BindInstanceBuffer(
            RenderBufferHandle buffer,
            int firstInstance,
            int instanceCount
        ) {}

        public override void BindInstanceBuffer(
            PersistentBufferHandle buffer,
            int firstInstance,
            int instanceCount
        ) {}

        public override void Draw(
            int vertexCount,
            int instanceCount = 1
        ) {}

        public override void DrawProcedural(
            int vertexCount,
            int instanceCount = 1
        ) {}

        public override void DrawIndexed(
            int indexCount,
            int instanceCount = 1
        ) {}

        public override void DrawIndirect(
            RenderBufferHandle buffer,
            int firstCommand = 0,
            int commandCount = 1
        ) {}

        public override void DrawIndirect(
            PersistentBufferHandle buffer,
            int firstCommand = 0,
            int commandCount = 1
        ) {}

        public override void Dispatch(
            int groupCountX,
            int groupCountY = 1,
            int groupCountZ = 1
        ) {}

        public override void DispatchIndirect(
            RenderBufferHandle buffer,
            int firstCommand = 0,
            int commandCount = 1
        ) {}

        public override void DispatchIndirect(
            PersistentBufferHandle buffer,
            int firstCommand = 0,
            int commandCount = 1
        ) {}

        public override void CopyTexture(
            RenderTextureHandle source,
            RenderTextureHandle destination
        ) {}

        public override void BlitTexture(
            RenderTextureHandle source,
            RenderTextureRegion sourceRegion,
            RenderTextureHandle destination,
            RenderTextureRegion destinationRegion
        ) {}

        public override void CopyBuffer(
            RenderBufferHandle source,
            RenderBufferHandle destination
        ) {}
    }

    private sealed class FailOncePresentationContext : IPresentationContext
    {
        private int m_registerCalls;

        public PlatformTextInputRequest? textInputRequest => null;

        public int registerCalls => m_registerCalls;

        public bool TryGetWindowID(
            uint viewportID,
            out uint windowID
        ) {
            windowID = 0;
            return false;
        }

        public void SetLayoutFile(string? filePath) {}

        public void LoadLayout(string? settings) {}

        public bool TryCaptureLayout(
            out string settings,
            bool force = false
        ) {
            settings = string.Empty;
            return false;
        }

        public void RenderFrame(
            Action drawFrame,
            Action? prepareFrame = null
        ) {
            prepareFrame?.Invoke();
            drawFrame();
        }

        public PresentationTextureHandle RegisterTexture(PersistentTextureHandle texture)
        {
            m_registerCalls++;
            if (m_registerCalls == 1)
            {
                throw new InvalidOperationException("Transient presentation registration failure.");
            }
            return new PresentationTextureHandle(1);
        }

        public bool UnregisterTexture(PresentationTextureHandle texture) => true;

        public void DrawImage(
            PresentationTextureHandle texture,
            Vector2 size
        ) {}

        public void DrawViewport(
            string id,
            PresentationTextureHandle texture,
            Vector2 size
        ) {}

        public IReadOnlyList<PresentationViewportInput> CaptureViewportInput() => [];

        public void PrepareFrame(ulong frameIndex) {}

        public void AddRenderPasses(
            RenderGraphBuilder graph,
            ulong frameIndex
        ) {}

        public void Dispose() {}
    }
}
