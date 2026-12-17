using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Rendering.Assets;
using Inno.Testing.Runtime;
using Inno.Testing.Source;

namespace Inno.Rendering.Runtime.Tests;

public abstract class RenderRuntimeFixture : IDisposable
{
    private readonly string m_cacheDirectory = Path.Combine(
        Path.GetTempPath(),
        "InnoRenderRuntimeTests",
        Guid.NewGuid().ToString("N")
    );

    protected readonly IdentityAllocator m_identities;
    private readonly IDisposable m_identityScope;
    protected readonly ModuleHost m_modules;
    protected readonly TypeCatalog m_types;
    protected readonly SerializationRegistry m_serialization;

    protected readonly ModelProbe m_firstModel = new();
    protected readonly ModelProbe m_secondModel = new();
    protected readonly PipelineProbe m_pipeline = new();
    protected readonly List<RenderViewport> m_viewports = [];
    protected readonly List<PresentationObservation> m_presentations = [];
    protected readonly ShaderProbe m_shader = new();
    protected readonly ReadbackProbe m_readback = new();
    protected readonly ProviderProbe m_provider = new();

    protected RenderRuntimeFixture()
    {
        _ = typeof(TextureAsset);
        m_identities = new IdentityAllocator();
        m_identityScope = m_identities.EnterScope();
        m_modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(EmptyRenderingKernelTests).Assembly)}
        );
        m_types = CreateCatalog(m_modules);
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
    }

    public void Dispose()
    {
        try
        {
            using IDisposable scope = m_identityScope;
            using ModuleHost modules = m_modules;
            using TypeCatalog types = m_types;
            m_serialization.Dispose();
        }
        finally
        {
            if (Directory.Exists(m_cacheDirectory))
            {
                Directory.Delete(m_cacheDirectory, recursive: true);
            }
        }
    }

    protected TypeCatalog CreateCatalog(ModuleHost modules) => new(modules, new ProbeTypeCatalogSource(BindProbe));

    protected DotNetModuleSource CreateRenderingPluginRequest()
        => new()
    {
        moduleName = "RenderingRuntimeReloadTests",
        artifactRootDirectory = Path.Combine(m_cacheDirectory, "Modules"),
        mainAssemblyPath = Path.Combine(
            AppContext.BaseDirectory,
            "Modules",
            "RenderingReload",
            "Inno.Rendering.Runtime.Reload.TestModule.dll"
        ),
        domain = AssemblyDomain.InnoPlugin,
        scope = AssemblyScope.Runtime
    };

    protected static void RunResourceFrame(
        Renderer runtime,
        Action<IRenderResourceService> inspect
    ) {
        runtime.SetPrimaryModelOutputEnabled(false);
        var data = new RenderFrameData();
        data.Set(ResourceProbePipeline.ACTION, inspect);
        runtime.Submit(
            new RenderRequest(
                "Resource ownership",
                RenderTarget.backbuffer,
                new RenderViewport(0, 0, 64, 64),
                new RenderPipelineAsset { pipelineTypeId = ResourceProbePipeline.EXTENSION_ID },
                data
            )
        );
        runtime.RenderFrame(0f);
    }

    protected static RenderRequest CreateRequest(
        string name,
        RenderPipelineAsset pipeline,
        int priority = 0
    ) => new(name, RenderTarget.backbuffer, new RenderViewport(0, 0, 64, 64), pipeline, priority: priority);

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected static (
        IAssemblyUnloadProbe monitor,
        IRenderRuntimeReloadTransaction transaction) RemoveRenderingPlugin(
            Renderer runtime,
            ModuleHost modules,
            DotNetModuleSource plugin
        ) {
        IRenderRuntimeReloadTransaction rendering = runtime.BeginExtensionReload();
        using AssemblyReloadSession removal = modules.BeginReload([], [plugin.moduleName]);
        removal.Activate();
        rendering.Prepare();
        rendering.Activate();
        IAssemblyUnloadProbe monitor = removal.Complete();
        rendering.Complete();
        return (monitor, rendering);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected static void ForceCollection()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }
    }

    private void BindProbe(object extension)
    {
        switch (extension)
        {
            case FirstTestRenderModel instance:
                instance.probe = m_firstModel;
                break;
            case SecondTestRenderModel instance:
                instance.probe = m_secondModel;
                break;
            case DisposablePipeline instance:
                instance.probe = m_pipeline;
                m_pipeline.createdCount++;
                break;
            case PendingFeature instance:
                instance.probe = m_pipeline;
                break;
            case CompositionLayerPipeline instance:
                instance.viewports = m_viewports;
                break;
            case PresentationPipeline instance:
                instance.observations = m_presentations;
                break;
            case PendingShaderPipeline instance:
                instance.probe = m_shader;
                break;
            case ReadbackPipeline instance:
                instance.probe = m_readback;
                break;
            case TestRequestProvider instance:
                instance.probe = m_provider;
                break;
        }
    }

    protected sealed class ModelProbe
    {
        internal bool enabled;
        internal bool requiresTextureTarget;
        internal int buildCount;
    }

    protected sealed class PipelineProbe
    {
        internal int createdCount;
        internal int disposedCount;
        internal bool rejectConfiguration;
        internal int pendingRetirements;
        internal int retirementAttempts;
        internal bool retirementExpired;
        internal int pendingFeatureRetirements;
        internal int featureRetirementAttempts;
    }

    protected sealed class ShaderProbe
    {
        internal MaterialAsset? material;
        internal ShaderContractID contract;
        internal ShaderPassRoleID role;
        internal bool resolved;
    }

    protected sealed class ReadbackProbe
    {
        internal PersistentTextureHandle texture;
        internal CancellationToken cancellationToken;
        internal Task<RenderTextureReadbackResult>? readback;
    }

    protected sealed class ProviderProbe
    {
        internal bool enabled;
        internal RenderPipelineAsset? pipeline;
        internal IRenderRequestSink? lastSink;
        internal bool failAfterSubmit;
        internal int submitCount;
        internal int pendingRetirements;
        internal int retirementAttempts;
        internal ContentReadScope? lastContent;
        internal RenderViewport? lastPresentationViewport;
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class ResourceProbePipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.resource-owner";

        internal static readonly RenderDataChannelID ACTION = new(EXTENSION_ID);

        public override void Build(RenderPipelineContext context)
        {
            Assert.True(context.request.data.TryGet(ACTION, out Action<IRenderResourceService>? action));
            action!(context.resourceService);
            context.graph.AddRasterPass("Resources", new RenderPhaseID("tests.resources"), 0, static (
                _,
                _
            ) => {}).HasSideEffect();
        }
    }

    [RenderModelExtension(EXTENSION_ID)]
    protected sealed class FirstTestRenderModel : IRenderModel
    {
        internal const string EXTENSION_ID = "tests.runtime.model.first";

        public bool CanRender(RenderOutputSession session) => probe.enabled;

        public RenderModelOutput Build(RenderOutputSession session)
        {
            probe.buildCount++;
            return new RenderModelOutput(
                "First Model",
                new RenderPipelineAsset { pipelineTypeId = CompositionLayerPipeline.EXTENSION_ID },
                new RenderFrameData()
            ) { requiresTextureTarget = probe.requiresTextureTarget };
        }

        public void Dispose() {}

        internal ModelProbe probe { private get; set; } = null!;
    }

    [RenderModelExtension(EXTENSION_ID)]
    protected sealed class SecondTestRenderModel : IRenderModel
    {
        internal const string EXTENSION_ID = "tests.runtime.model.second";

        public bool CanRender(RenderOutputSession session) => probe.enabled;

        public RenderModelOutput Build(RenderOutputSession session)
        {
            probe.buildCount++;
            return new RenderModelOutput(
                "Second Model",
                new RenderPipelineAsset { pipelineTypeId = CompositionLayerPipeline.EXTENSION_ID },
                new RenderFrameData()
            );
        }

        public void Dispose() {}

        internal ModelProbe probe { private get; set; } = null!;
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class DisposablePipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.disposable";

        public override void Build(RenderPipelineContext context) => _ = context;

        internal PipelineProbe probe { private get; set; } = null!;

        protected override void OnConfigure(
            SerializedRenderExtensionState state,
            RenderExtensionStateContext settings
        ) {
            _ = state;
            if (probe.rejectConfiguration)
            {
                throw new InvalidOperationException("Rejected pipeline configuration candidate.");
            }
        }

        protected override void Dispose(bool disposing)
        {
            _ = disposing;
            probe.retirementAttempts++;
            if (probe.retirementExpired)
            {
                throw new RetirementTimeoutException("The pipeline-owned device work exceeded its deadline.");
            }
            if (probe.pendingRetirements > 0)
            {
                probe.pendingRetirements--;
                throw new RetirementPendingException("Pipeline work remains active.");
            }
            probe.disposedCount++;
        }
    }

    [RenderFeatureExtension(EXTENSION_ID)]
    protected sealed class PendingFeature : RenderPipelineFeature, IDisposable
    {
        internal const string EXTENSION_ID = "tests.runtime.pending-feature";

        public override void AddRenderPasses(RenderFeatureContext context) {}

        public void Dispose()
        {
            probe.featureRetirementAttempts++;
            Assert.Equal(0, probe.disposedCount);
            if (probe.pendingFeatureRetirements > 0)
            {
                probe.pendingFeatureRetirements--;
                throw new RetirementPendingException("Feature work remains active.");
            }
        }

        internal PipelineProbe probe { private get; set; } = null!;
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class CompositionLayerPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.composition-layer";

        public override void Build(RenderPipelineContext context)
        {
            viewports.Add(context.request.viewport);
            RasterPassBuilder pass = context.graph.AddRasterPass(
                "Scene Color",
                new RenderPhaseID("tests.runtime.composition-layer"),
                0,
                static (
                    _,
                    _
                ) => {}
            );
            if (context.outputTexture.isValid)
            {
                pass.UseColorAttachment(
                    context.outputTexture,
                    0,
                    RenderLoadAction.Clear,
                    RenderStoreAction.Store,
                    new RenderClearColor(0f, 0f, 0f, 0f)
                );
            }
            else
            {
                pass.ClearPresentationTarget(default).HasSideEffect();
            }
        }

        internal List<RenderViewport> viewports { private get; set; } = null!;
    }

    [RenderFeatureExtension(EXTENSION_ID)]
    protected sealed class InvalidGraphFeature : RenderPipelineFeature
    {
        internal const string EXTENSION_ID = "tests.runtime.invalid-graph-feature";
        internal static readonly RenderResourceID REJECTED_RESOURCE = new("rejected");

        public override void AddRenderPasses(RenderFeatureContext context)
        {
            RenderTextureHandle rejected = context.graph.CreateTexture(
                "Rejected",
                new RenderTextureDescriptor(4, 4, RenderTextureFormat.RGBA8, RenderTextureUsage.ColorAttachment)
            );
            context.resources.PublishTexture(REJECTED_RESOURCE, rejected);
            context.graph.AddRasterPass("Rejected", new RenderPhaseID("tests.runtime.rejected"), 0, static (
                _,
                _
            ) => {}).HasSideEffect().After(new RenderPhaseID("tests.runtime.visible")).Before(new RenderPhaseID("tests.runtime.visible"));
        }
    }

    [RenderFeatureExtension(EXTENSION_ID)]
    protected sealed class IndependentGraphFeature : RenderPipelineFeature
    {
        internal const string EXTENSION_ID = "tests.runtime.independent-graph-feature";

        public override void AddRenderPasses(RenderFeatureContext context)
        {
            if (context.resources.TryGetTexture(InvalidGraphFeature.REJECTED_RESOURCE, out _))
            {
                throw new InvalidOperationException("A rejected feature published a semantic resource.");
            }
            context.graph.AddRasterPass("Surviving Feature", new RenderPhaseID("tests.runtime.surviving"), 0, static (
                _,
                _
            ) => {}).HasSideEffect();
        }
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class SideEffectPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.side-effect";

        public override void Build(RenderPipelineContext context)
            => context.graph
                .AddRasterPass(
                    "Visible",
                    new RenderPhaseID("tests.runtime.visible"),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .HasSideEffect();
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class PresentationPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.presentation";

        public override void Build(RenderPipelineContext context)
        {
            observations.Add(new PresentationObservation(context.request.name, context.preservePresentationTarget));
            context.graph
                .AddRasterPass(
                    "Presentation",
                    new RenderPhaseID("tests.runtime.presentation"),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .HasSideEffect();
        }

        internal List<PresentationObservation> observations { private get; set; } = null!;
    }

    protected readonly record struct PresentationObservation(
        string requestName,
        bool preserveTarget
    );

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class UploadPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.upload";

        public override void Build(RenderPipelineContext context)
        {
            var layout = new RenderVertexLayout(
                [
                    new RenderVertexAttribute(RenderVertexSemantic.Position, RenderVertexFormat.Float3)
                ]
            );
            var descriptor = new RenderBufferUploadDescriptor(layout.stride, RenderBufferUsage.Vertex, layout);
            _ = context.uploads.UploadBuffer(descriptor, new byte[layout.stride * 3], "Vertices");
            _ = context.uploads.UploadBuffer(descriptor, new byte[layout.stride * 3], "Vertices");
        }
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class PendingShaderPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.pending-shader";

        public override void Build(RenderPipelineContext context)
        {
            probe.resolved = context.resourceService.TryResolveGraphicsMaterial(
                probe.material ?? throw new InvalidOperationException("A test material is required."),
                probe.contract,
                probe.role,
                null,
                null,
                out _
            );
            context.graph
                .AddRasterPass(
                    "Submit While Compiling",
                    new RenderPhaseID("tests.runtime.pending-shader"),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .HasSideEffect();
        }

        internal ShaderProbe probe { private get; set; } = null!;
    }

    [RenderPipelineExtension(EXTENSION_ID)]
    protected sealed class ReadbackPipeline : RenderPipeline
    {
        internal const string EXTENSION_ID = "tests.runtime.readback";

        public override void Build(RenderPipelineContext context)
        {
            byte[] update = Enumerable.Range(0, 16).Select(static value => (byte)value).ToArray();
            context.resourceService.UpdateTexture(probe.texture, new RenderTextureRegion(0, 1, 1, 0, 2, 2), update);
            probe.readback ??= context.resourceService
                .ReadTextureAsync(probe.texture, cancellationToken: probe.cancellationToken)
                .AsTask();
            context.graph
                .AddRasterPass(
                    "Readback Submission",
                    new RenderPhaseID("tests.runtime.readback"),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .HasSideEffect();
        }

        internal ReadbackProbe probe { private get; set; } = null!;
    }

    [RenderRequestProviderExtension(EXTENSION_ID)]
    protected sealed class TestRequestProvider : RenderRequestProvider
    {
        internal const string EXTENSION_ID = "tests.runtime.request-provider";

        public override void Submit(RenderRequestProviderContext context)
        {
            if (!probe.enabled)
            {
                return;
            }
            probe.submitCount++;
            probe.lastContent = context.content;
            probe.lastSink = context.requests;
            probe.lastPresentationViewport = context.primaryPresentationViewport;
            if (probe.pipeline is null)
            {
                return;
            }
            context.requests.Submit(CreateRequest("Provider Request", probe.pipeline));
            if (probe.failAfterSubmit)
            {
                throw new InvalidOperationException("Provider failed after submitting a request.");
            }
        }

        internal ProviderProbe probe { private get; set; } = null!;

        protected override void Dispose(bool disposing)
        {
            probe.retirementAttempts++;
            if (probe.pendingRetirements > 0)
            {
                probe.pendingRetirements--;
                throw new RetirementPendingException("Provider work remains active.");
            }
        }
    }

    protected sealed class SideEffectContributor : IRenderFrameGraphContributor
    {
        public void PrepareFrame(ulong frameIndex) => _ = frameIndex;

        public void AddRenderPasses(
            RenderGraphBuilder graph,
            ulong frameIndex
        ) {
            _ = frameIndex;
            graph
                .AddRasterPass(
                    "Overlay",
                    new RenderPhaseID("tests.runtime.overlay"),
                    0,
                    static (
                        _,
                        _
                    ) => {}
                )
                .HasSideEffect();
        }
    }

    protected sealed class TestCompositionProgramProvider : IRenderLayerCompositionProgramProvider
    {
        public GraphicsPipelineDescriptor CreateDescriptor(
            GraphicsCapabilities capabilities,
            RenderVertexLayout vertexLayout
        ) {
            _ = capabilities;
            return new GraphicsPipelineDescriptor(
                [1],
                [1],
                [new RenderShaderBindingDescriptor(
                    new RenderBindingID("s_tex"),
                    RenderShaderBindingKind.Texture,
                    0,
                    nativeName: "s_tex"
                )],
                vertexLayout
            );
        }

        public GraphicsPipelineDescriptor CreateOutputTransferDescriptor(
            GraphicsCapabilities capabilities,
            RenderVertexLayout vertexLayout
        ) => CreateDescriptor(capabilities, vertexLayout);
    }

    protected sealed class TestDiagnosticSink : IDiagnosticReporter
    {
        public void Publish(Diagnostic diagnostic) => items.Add(diagnostic);

        public void Resolve(
            string code,
            string? semanticID = null,
            Guid? objectID = null
        ) => items.RemoveAll(diagnostic => (
            string.Equals(diagnostic.code, code, StringComparison.Ordinal)
            && string.Equals(diagnostic.semanticID, semanticID, StringComparison.Ordinal) && diagnostic.objectID == objectID
        ));

        public void Replace(IEnumerable<Diagnostic> diagnostics)
        {
            items.Clear();
            items.AddRange(diagnostics);
        }

        internal List<Diagnostic> items { get; } = [];
    }

    protected sealed class TestDeviceProxy : RenderDevice, IRenderDevice
    {
        private static readonly GraphicsCapabilities CAPABILITIES = new(
            GraphicsApi.noop,
            GraphicsCapability.None,
            new GraphicsLimits(64, 4, 4096, 8),
            Enum.GetValues<RenderTextureFormat>(),
            Enum.GetValues<RenderTextureFormat>(),
            [],
            [],
            originBottomLeft: false,
            homogeneousDepth: false
        );

        private int m_bufferCreationCount;

        public RenderDeviceFrameCounters frameCounters { get; internal set; }
        public RenderDeviceAllocationCounters? allocationCounters { get; internal set; }

        public GraphicsCapabilities capabilities { get; internal set; } = CAPABILITIES;
        public override uint generation => 1;
        public RenderPresentationSize? presentationSize { get; set; } = new(1, 1);

        public RenderPresentationSize? primaryPresentationSize
        {
            get => presentationSize;
            private set => presentationSize = value;
        }

        public bool primaryPresentationEncodesSrgb { get; set; } = true;

        public void SetVerticalSync(bool enabled) => verticalSync = enabled;

        public void BeginFrame()
        {
            Assert.False(frameOpen);
            frameOpen = true;
        }

        public void Execute(
            CompiledRenderGraph graph,
            ulong frameIndex
        ) {
            Assert.True(frameOpen);
            _ = frameIndex;
            Assert.All(graph.buffers, buffer => Assert.DoesNotContain(buffer.persistentHandle, destroyedBuffers));
            executeCount++;
            lastGraph = graph;
        }

        public uint EndFrame()
        {
            Assert.True(frameOpen);
            endFrameCount++;
            if (failNextEndFrame)
            {
                failNextEndFrame = false;
                throw new InvalidOperationException("The device failed to submit the frame.");
            }
            frameOpen = false;
            return checked((uint)endFrameCount);
        }

        public void SetPrimaryPresentationSize(RenderPresentationSize? size) => primaryPresentationSize = size;

        public PersistentTextureHandle CreateTexture(
            RenderTextureDescriptor descriptor,
            string name
        ) {
            Assert.True(frameOpen);
            _ = descriptor;
            _ = name;
            PersistentTextureHandle texture = CreatePersistentTextureHandle(checked((ulong)createdTextures.Count + 1));
            createdTextures.Add(texture);
            return texture;
        }

        public void UpdateTexture(
            PersistentTextureHandle texture,
            ReadOnlySpan<byte> data,
            int mipLevel = 0,
            int arrayLayer = 0
        ) {
            _ = texture;
            _ = data;
            _ = mipLevel;
            _ = arrayLayer;
        }

        public void UpdateTextureRegion(
            PersistentTextureHandle texture,
            RenderTextureRegion region,
            ReadOnlySpan<byte> data
        ) {
            _ = texture;
            _ = region;
            _ = data;
        }

        public RenderTextureReadbackHandle BeginTextureReadback(
            PersistentTextureHandle texture,
            int mipLevel = 0
        ) {
            _ = texture;
            _ = mipLevel;
            return default;
        }

        public bool TryGetTextureReadback(
            RenderTextureReadbackHandle readback,
            out RenderTextureReadbackResult? result
        ) {
            _ = readback;
            result = null;
            return false;
        }

        public bool CancelTextureReadback(RenderTextureReadbackHandle readback)
        {
            _ = readback;
            return true;
        }

        public void DestroyTexture(PersistentTextureHandle texture)
        {
            Assert.True(frameOpen);
            textureRetirementAttempts++;
            if (failFirstTextureRetirement)
            {
                failFirstTextureRetirement = false;
                throw new InvalidOperationException("Texture retirement failed.");
            }
            if (texture == pendingTextureRetirement)
            {
                pendingTextureRetirement = default;
                throw new RetirementPendingException("Texture still has pending work.");
            }
            destroyedTextures.Add(texture);
        }

        public PersistentBufferHandle CreateBuffer(
            PersistentBufferDescriptor descriptor,
            ReadOnlySpan<byte> initialData,
            string name
        ) {
            m_bufferCreationCount++;
            if (m_bufferCreationCount == failBufferCreationAt)
            {
                throw new InvalidOperationException("Native allocation rejected.");
            }
            PersistentBufferHandle handle = CreatePersistentBufferHandle((ulong)m_bufferCreationCount);
            createdBuffers.Add(handle);
            return handle;
        }

        public void UpdateBuffer(
            PersistentBufferHandle buffer,
            ReadOnlySpan<byte> data,
            int startElement = 0
        ) {
            _ = buffer;
            _ = data;
            _ = startElement;
        }

        public void DestroyBuffer(PersistentBufferHandle buffer)
        {
            Assert.DoesNotContain(buffer, destroyedBuffers);
            destroyedBuffers.Add(buffer);
        }

        public GraphicsPipelineHandle CreateGraphicsPipeline(
            GraphicsPipelineDescriptor descriptor,
            string name
        ) {
            _ = descriptor;
            _ = name;
            return default;
        }

        public void DestroyGraphicsPipeline(GraphicsPipelineHandle pipeline) => _ = pipeline;

        public ComputePipelineHandle CreateComputePipeline(
            ComputePipelineDescriptor descriptor,
            string name
        ) {
            _ = descriptor;
            _ = name;
            return default;
        }

        public void DestroyComputePipeline(ComputePipelineHandle pipeline) => _ = pipeline;

        public void Dispose() {}

        internal bool verticalSync { get; private set; }

        internal List<PersistentBufferHandle> createdBuffers { get; } = [];
        internal List<PersistentBufferHandle> destroyedBuffers { get; } = [];
        internal int failBufferCreationAt { get; set; }

        internal List<PersistentTextureHandle> createdTextures { get; } = [];
        internal List<PersistentTextureHandle> destroyedTextures { get; } = [];
        internal bool frameOpen { get; private set; }
        internal int endFrameCount { get; private set; }
        internal bool failNextEndFrame { get; set; }
        internal int executeCount { get; private set; }
        internal int textureRetirementAttempts { get; private set; }
        internal bool failFirstTextureRetirement { get; set; }
        internal PersistentTextureHandle pendingTextureRetirement { get; set; }
        internal CompiledRenderGraph? lastGraph { get; private set; }

        internal void ReleaseRecordedGraph() => lastGraph = null;

        internal static IRenderDevice Create(out TestDeviceProxy proxy)
        {
            proxy = new TestDeviceProxy();
            return proxy;
        }
    }

    protected sealed class RecordingRenderDevice : RenderDevice, IRenderDevice
    {
        private readonly RenderTextureDescriptor m_readbackDescriptor = new(
            4,
            4,
            RenderTextureFormat.RGBA8,
            RenderTextureUsage.Readback
        );

        private readonly RenderTextureReadbackHandle m_readbackHandle;
        private bool m_readbackCancellationRequested;
        private bool m_readbackNativeRetired;

        internal RecordingRenderDevice(bool supportsReadback = false)
        {
            this.capabilities = new GraphicsCapabilities(
                GraphicsApi.noop,
                supportsReadback ? GraphicsCapability.TextureReadback : GraphicsCapability.None,
                new GraphicsLimits(64, 4, 4096, 8),
                Enum.GetValues<RenderTextureFormat>(),
                Enum.GetValues<RenderTextureFormat>(),
                [],
                [],
                originBottomLeft: false,
                homogeneousDepth: false
            );
            this.textureHandle = CreatePersistentTextureHandle(1UL);
            m_readbackHandle = CreateRenderTextureReadbackHandle(1UL);
        }

        public GraphicsCapabilities capabilities { get; }

        public override uint generation => 1;
        public RenderPresentationSize? primaryPresentationSize { get; private set; } = new(1, 1);
        public bool primaryPresentationEncodesSrgb => true;

        public void SetVerticalSync(bool enabled) => verticalSync = enabled;

        public void BeginFrame()
        {
            beginFrameCount++;
            if (m_readbackCancellationRequested && readbackRetirementFramesAfterCancellation > 0)
            {
                readbackRetirementFramesAfterCancellation--;
                m_readbackNativeRetired = readbackRetirementFramesAfterCancellation == 0;
            }
        }

        public void Execute(
            CompiledRenderGraph graph,
            ulong frameIndex
        ) {
            _ = graph;
            _ = frameIndex;
            executeCount++;
        }

        public uint EndFrame()
        {
            endFrameCount++;
            return checked((uint)endFrameCount);
        }

        public void SetPrimaryPresentationSize(RenderPresentationSize? size) => primaryPresentationSize = size;

        public PersistentTextureHandle CreateTexture(
            RenderTextureDescriptor descriptor,
            string name
        ) {
            _ = descriptor;
            _ = name;
            return default;
        }

        public void UpdateTexture(
            PersistentTextureHandle texture,
            ReadOnlySpan<byte> data,
            int mipLevel = 0,
            int arrayLayer = 0
        ) {
            _ = texture;
            _ = data;
            _ = mipLevel;
            _ = arrayLayer;
        }

        public void UpdateTextureRegion(
            PersistentTextureHandle texture,
            RenderTextureRegion region,
            ReadOnlySpan<byte> data
        ) {
            Assert.Equal(textureHandle, texture);
            updatedRegion = region;
            updatedBytes = data.ToArray();
        }

        public RenderTextureReadbackHandle BeginTextureReadback(
            PersistentTextureHandle texture,
            int mipLevel = 0
        ) {
            Assert.Equal(textureHandle, texture);
            _ = mipLevel;
            return m_readbackHandle;
        }

        public bool TryGetTextureReadback(
            RenderTextureReadbackHandle readback,
            out RenderTextureReadbackResult? result
        ) {
            Assert.Equal(m_readbackHandle, readback);
            result = readbackReady
                     ? new RenderTextureReadbackResult(
                         m_readbackDescriptor,
                         0,
                         16,
                         Enumerable.Repeat((byte)37, 64).ToArray()
                     )
                     : null;
            return result is not null;
        }

        public bool CancelTextureReadback(RenderTextureReadbackHandle readback)
        {
            Assert.Equal(m_readbackHandle, readback);
            cancelReadbackCount++;
            if (m_readbackNativeRetired)
            {
                return true;
            }
            if (readbackRetirementFramesAfterCancellation == 0)
            {
                return true;
            }
            m_readbackCancellationRequested = true;
            Assert.False(Assert.IsType<Task<RenderTextureReadbackResult>>(activeReadback).IsCompleted);
            return false;
        }

        public void DestroyTexture(PersistentTextureHandle texture) => _ = texture;

        public PersistentBufferHandle CreateBuffer(
            PersistentBufferDescriptor descriptor,
            ReadOnlySpan<byte> initialData,
            string name
        ) {
            _ = descriptor;
            _ = initialData;
            _ = name;
            createBufferCount++;
            return default;
        }

        public void UpdateBuffer(
            PersistentBufferHandle buffer,
            ReadOnlySpan<byte> data,
            int startElement = 0
        ) {
            _ = buffer;
            _ = data;
            bufferUpdateOffsets.Add(startElement);
        }

        public void DestroyBuffer(PersistentBufferHandle buffer)
        {
            bufferRetirementAttempts++;
            if (pendingBufferRetirements > 0)
            {
                pendingBufferRetirements--;
                Assert.Equal(0, cancelReadbackCount);
                Assert.False(Assert.IsType<Task<RenderTextureReadbackResult>>(activeReadback).IsCompleted);
                Assert.Equal(1, endFrameCount);
                throw new RetirementPendingException("Upload work remains active.");
            }
        }

        public GraphicsPipelineHandle CreateGraphicsPipeline(
            GraphicsPipelineDescriptor descriptor,
            string name
        ) {
            if (name == failProgramName) throw new InvalidOperationException("Injected program allocation failure.");
            GraphicsPipelineHandle handle = CreateGraphicsPipelineHandle(checked((ulong)createdPrograms.Count + 1));
            createdPrograms.Add(handle);
            programDescriptors.Add(descriptor);
            return handle;
        }

        public void DestroyGraphicsPipeline(GraphicsPipelineHandle pipeline)
        {
            programRetirementAttempts++;
            if (pendingProgramRetirements > 0)
            {
                pendingProgramRetirements--;
                throw new RetirementPendingException("Injected unfinished program retirement.");
            }
            Assert.DoesNotContain(pipeline, destroyedPrograms);
            destroyedPrograms.Add(pipeline);
            if (failedProgramRetirements > 0)
            {
                failedProgramRetirements--;
                throw new InvalidOperationException("Injected completed program retirement failure.");
            }
        }

        public ComputePipelineHandle CreateComputePipeline(
            ComputePipelineDescriptor descriptor,
            string name
        ) {
            _ = descriptor;
            _ = name;
            return default;
        }

        public void DestroyComputePipeline(ComputePipelineHandle pipeline) => _ = pipeline;

        public void Dispose() {}

        internal Task<RenderTextureReadbackResult>? activeReadback { get; set; }
        internal List<GraphicsPipelineHandle> createdPrograms { get; } = [];
        internal List<GraphicsPipelineHandle> destroyedPrograms { get; } = [];
        internal List<GraphicsPipelineDescriptor> programDescriptors { get; } = [];
        internal string? failProgramName { get; set; }
        internal int pendingProgramRetirements { get; set; }
        internal int failedProgramRetirements { get; set; }
        internal int programRetirementAttempts { get; private set; }
        internal bool verticalSync { get; private set; }

        internal List<int> bufferUpdateOffsets { get; } = [];
        internal PersistentTextureHandle textureHandle { get; }
        internal RenderTextureRegion? updatedRegion { get; private set; }
        internal byte[] updatedBytes { get; private set; } = [];
        internal bool readbackReady { get; set; }
        internal int cancelReadbackCount { get; private set; }
        internal int readbackRetirementFramesAfterCancellation { get; set; }
        internal int pendingBufferRetirements { get; set; }
        internal int bufferRetirementAttempts { get; private set; }
        internal int createBufferCount { get; private set; }
        internal int endFrameCount { get; private set; }
        internal int beginFrameCount { get; private set; }
        internal int executeCount { get; private set; }
    }

    protected sealed class DelayedTextureArtifactSource
    {
        private readonly TaskCompletionSource<byte[]> m_completion = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        internal ManualResetEventSlim started { get; } = new(initialState: false);
        internal bool isCompleted => m_completion.Task.IsCompleted;

        internal Task<byte[]> LoadAsync(CancellationToken cancellationToken = default)
        {
            started.Set();
            return m_completion.Task.WaitAsync(cancellationToken);
        }

        internal void Complete(byte[] data) => m_completion.TrySetResult(data);
    }

    protected sealed class DelayedArtifactProvider(DelayedTextureArtifactSource compiler) : IRenderTargetArtifactProvider
    {
        private Task<byte[]>? m_texture;

        public ShaderDefinition ReadShaderDefinition(RenderShaderArtifact artifact)
            => throw new InvalidOperationException("This pending provider never publishes a shader artifact.");

        public RenderTargetArtifactStatus GetShaderArtifact(
            ShaderAsset shader,
            RenderShaderVariant variant,
            GraphicsCapabilities capabilities,
            out RenderShaderArtifact? artifact
        ) {
            _ = shader;
            _ = variant;
            _ = capabilities;
            artifact = null;
            return shaderStatus;
        }

        public RenderTargetArtifactStatus GetTextureArtifact(
            RenderTextureArtifactReference texture,
            out ReadOnlyMemory<byte> artifact
        ) {
            _ = texture;
            m_texture ??= compiler.LoadAsync();
            if (m_texture.IsCompletedSuccessfully)
            {
                artifact = m_texture.Result;
                return RenderTargetArtifactStatus.Ready;
            }
            artifact = ReadOnlyMemory<byte>.Empty;
            return RenderTargetArtifactStatus.Pending;
        }

        internal RenderTargetArtifactStatus shaderStatus { get; set; } = RenderTargetArtifactStatus.Pending;
    }
}
