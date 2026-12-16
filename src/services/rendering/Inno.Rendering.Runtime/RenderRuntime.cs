using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Runtime.Contracts;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Owns the sole graphics frame boundary and executes model-neutral render requests.
/// </summary>
[RuntimeModule("inno.runtime.rendering", order = 1000, lifetime = RuntimeModuleLifetime.Host, backend = typeof(RenderBackend))]
public sealed partial class RenderRuntime : RuntimeModule, IRenderRequestSink, IViewContentCollector
{
    private const int MAX_QUEUED_REQUESTS = 4096;

    private static readonly RenderPhaseID PRESENTATION_BACKGROUND_PHASE = new("inno.runtime.presentation-background");

    private static readonly RenderClearColor PRESENTATION_BACKGROUND_COLOR = new(0f, 0f, 0f, 1f);

    private readonly InputExecutionContext m_inputExecutionContext = new();
    private readonly GraphicsSettingsExecutionContext m_graphicsSettingsExecutionContext = new();
    private readonly object m_requestLock = new();
    private readonly object m_contributorLock = new();
    private readonly Dictionary<RenderPipelineAsset, GenerationCacheEntry> m_generations = [];
    private readonly List<RenderPipelineAsset> m_retiredAssets = [];
    private readonly List<RenderRequest> m_pendingRequests = [];
    private readonly List<RenderRequest> m_currentRequests = [];
    private readonly List<CompositionRequest> m_pendingCompositions = [];
    private readonly List<CompositionRequest> m_currentCompositions = [];
    private readonly List<IRenderFrameGraphContributor> m_contributors = [];
    private readonly RenderFrameScratch m_scratch = new();
    private readonly Dictionary<FrameIssueKey, Diagnostic> m_previousFrameIssues = [];
    private readonly Dictionary<FrameIssueKey, Diagnostic> m_currentFrameIssues = [];
    private IRenderDevice m_device = null!;
    private IDiagnosticReporter m_diagnostics = null!;
    private Func<ContentReadScope>? m_contentScopeProvider;
    private Func<InputSnapshot>? m_inputSnapshotProvider;
    private Func<RenderPresentationSize?>? m_primaryInputSurfaceSizeProvider;
    private Func<RenderPresentationSize, RenderViewport>? m_primaryPresentationViewportProvider;
    private RenderTexture? m_modelOutputTarget;
    private RenderResourceService m_resourceService = null!;
    private RenderFrameUploadService m_uploads = null!;
    private RenderLayerCompositor m_compositor = null!;
    private RenderExtensionRegistry m_extensions = null!;
    private GraphicsSettingsState m_graphicsSettings = null!;
    private RenderContributorSnapshot m_contributorSnapshot = RenderContributorSnapshot.EMPTY;
    private RenderContributorSnapshot m_frameContributors = RenderContributorSnapshot.EMPTY;
    private long m_prunedTypeCacheVersion = -1;
    private ulong m_frameIndex;
    private uint m_graphGeneration;
    private RenderExtensionRegistry.RequestProviderGeneration? m_requestProviders;
    private bool m_acceptingCurrentFrame;
    private bool m_disposed;
    private RenderRetirementQueue? m_retirement;
    private bool m_frameOpen;
    private RenderRuntimeReloadSession? m_reloadSession;
    private RenderPresentationSize? m_primaryPresentationSize;
    private RenderViewport? m_primaryPresentationViewport;
    private RenderOutputRoute? m_primaryRoute;
    private bool m_primaryModelOutputEnabled = true;
    private InputSnapshot m_frameInput = InputSnapshot.empty;

    /// <summary>
    /// Gets persistent offscreen target services for viewport presentation.
    /// </summary>
    public RenderTargetStore targets { get; private set; } = null!;

    /// <summary>
    /// Gets backend-neutral persistent resource resolution for host-owned previews and rendering integrations.
    /// </summary>
    public IRenderResourceService resources => m_resourceService;

    /// <summary>
    /// Gets the generation-scoped collector used by rendering models for world content.
    /// </summary>
    public IViewContentCollector viewContent => this;

    /// <summary>
    /// Gets the monotonic index of the current or most recently completed output frame.
    /// </summary>
    public ulong currentFrameIndex => m_frameIndex;

    /// <summary>
    /// Gets the last published frame statistics, or null when the host has no recorded frame.
    /// </summary>
    public RenderFrameStatistics? frameStatistics => m_graphicsSettings.frameStatistics;

    /// <summary>
    /// Gets the default pipeline type identifier, or null when no pipeline is selected.
    /// </summary>
    public string? defaultPipelineTypeID => m_graphicsSettings.defaultPipeline?.pipelineTypeId;

    /// <summary>
    /// Gets the non-zero rendering-device generation that owns persistent handles.
    /// </summary>
    public uint deviceGeneration => m_device.generation;

    /// <summary>
    /// Gets a detached control-thread snapshot of resource occupancy, high-water marks and rejected admissions.
    /// </summary>
    public RenderResourceStatistics resourceStatistics
        => m_resourceService.statistics with
    {
        uploadPages = m_uploads.pageCount,
        uploadResidentBytes = m_uploads.residentBytes,
        uploadPeakBytes = m_uploads.peakResidentBytes,
        uploadedFrameBytes = m_uploads.frameBytes,
        rejectedUploads = m_uploads.rejectedCount,
        targets = targets.count,
        rejectedTargets = targets.rejectedCount
    };

    /// <summary>
    /// Collects frame requests from rendering models and registered providers.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyList<ViewContentItem> Collect(ViewContentContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        EnsureActive();
        var sink = new ViewContentSink();
        foreach (RenderExtensionRegistry.ContentSourceEntry entry in m_extensions.extensions.sources.sources)
        {
            if (context.sourceIDs is { } sourceIDs
                && !sourceIDs.Contains(entry.id, StringComparer.Ordinal)
            ) {
                continue;
            }
            try
            {
                entry.source.Collect(context, sink);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                PublishFrameIssue(
                    new Diagnostic(
                        "RENDER_VIEW_CONTENT_SOURCE_FAILED",
                        $"View content source '{entry.id}' was isolated after failure: {exception}",
                        DiagnosticSeverity.Error,
                        entry.id
                    )
                );
            }
        }
        return sink.items;
    }

    /// <summary>
    /// Binds this rendering runtime to script-facing graphics APIs for the current asynchronous execution flow.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out execution scope owned by the caller.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when this rendering runtime has been disposed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Retirement has started or generation cleanup has faulted the owner.
    /// </exception>
    public IDisposable EnterExecutionScope()
    {
        EnsureActive();
        return m_graphicsSettingsExecutionContext.Enter(m_graphicsSettings);
    }

    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
    {
        TypeCatalog types = context.types;
        RenderBackend backend = context.backends.Get<RenderBackend>();
        IRenderDevice device = backend.device;
        IDiagnosticReporter diagnostics = backend.diagnostics;
        IEnumerable<IRenderFrameGraphContributor>? contributors = backend.contributors;
        IRenderTargetArtifactProvider? targetArtifacts = backend.targetArtifacts;
        Func<ContentReadScope>? contentScopeProvider = backend.contentScopeProvider;
        Func<RenderPresentationSize, RenderViewport>? primaryPresentationViewportProvider = backend.primaryPresentationViewportProvider;
        RenderResourceLimits? resourceLimits = backend.resourceLimits;
        Func<InputSnapshot>? inputSnapshotProvider = backend.inputSnapshotProvider;
        Func<RenderPresentationSize?>? primaryInputSurfaceSizeProvider = backend.primaryInputSurfaceSizeProvider;
        IRenderLayerCompositionProgramProvider? compositionProgramProvider = backend.compositionProgramProvider;
        RenderTexture? modelOutputTarget = backend.modelOutputTarget;
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(diagnostics);
        resourceLimits ??= new RenderResourceLimits();
        resourceLimits.Validate();
        m_device = device;
        m_diagnostics = diagnostics;
        if (contributors is not null)
        {
            foreach (IRenderFrameGraphContributor contributor in contributors)
            {
                if (contributor is null || m_contributors.Contains(contributor))
                {
                    throw new ArgumentException("Initial contributors must contain unique non-null instances.", nameof(contributors));
                }
                m_contributors.Add(contributor);
            }
        }
        m_contributorSnapshot = new RenderContributorSnapshot(m_contributors);
        m_contentScopeProvider = contentScopeProvider;
        m_inputSnapshotProvider = inputSnapshotProvider;
        m_primaryInputSurfaceSizeProvider = primaryInputSurfaceSizeProvider;
        m_primaryPresentationViewportProvider = primaryPresentationViewportProvider;
        m_modelOutputTarget = modelOutputTarget;
        m_extensions = new RenderExtensionRegistry(types);
        m_graphicsSettings = new GraphicsSettingsState(m_device.capabilities);
        m_resourceService = new RenderResourceService(m_device, m_diagnostics, targetArtifacts, resourceLimits);
        m_uploads = new RenderFrameUploadService(m_device, resourceLimits);
        m_compositor = new RenderLayerCompositor(m_device, compositionProgramProvider);
        targets = new RenderTargetStore(device, resourceLimits.targets);
        EnsureActive();
    }

    /// <summary>
    /// Releases every runtime rendering generation, persistent target, upload, and GPU resource
    /// owned by this instance.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected override void OnStop(RuntimeContext context) => ReleaseRendering();

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_retirement is not null)
        {
            throw new InvalidOperationException("Rendering retirement has started and cannot accept new work.");
        }
        m_extensions.EnsureHealthy();
    }
}
