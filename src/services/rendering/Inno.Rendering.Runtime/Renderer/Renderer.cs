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

namespace Inno.Rendering.Runtime;

/// <summary>
/// Owns the sole graphics frame boundary and executes model-neutral render requests.
/// </summary>
public sealed partial class Renderer : IDisposable, IRenderRequestSink, IViewContentCollector
{
    private static readonly RenderPhaseID PRESENTATION_BACKGROUND_PHASE = new("inno.runtime.presentation-background");

    private static readonly RenderClearColor PRESENTATION_BACKGROUND_COLOR = new(0f, 0f, 0f, 1f);

    private readonly RenderOutput? m_output;
    private readonly GraphicsSettingsExecutionContext m_graphicsSettingsExecutionContext = new();
    private readonly RenderRequestQueue m_requests = new();
    private readonly object m_contributorLock = new();
    private readonly Dictionary<RenderPipelineAsset, GenerationCacheEntry> m_generations = [];
    private readonly List<RenderPipelineAsset> m_retiredAssets = [];
    private readonly List<IRenderFrameGraphContributor> m_contributors = [];
    private readonly RenderFrameScratch m_scratch = new();
    private readonly Dictionary<FrameIssueKey, Diagnostic> m_previousFrameIssues = [];
    private readonly Dictionary<FrameIssueKey, Diagnostic> m_currentFrameIssues = [];
    private readonly IRenderDevice m_device;
    private readonly IDiagnosticReporter m_diagnostics;
    private readonly Func<ContentReadScope>? m_contentScopeProvider;
    private readonly Func<InputSnapshot>? m_inputSnapshotProvider;
    private readonly Func<RenderPresentationSize?>? m_primaryInputSurfaceSizeProvider;
    private readonly Func<RenderPresentationSize, RenderViewport>? m_primaryPresentationViewportProvider;
    private readonly RenderTexture? m_modelOutputTarget;
    private readonly RenderResourceService m_resourceService;
    private readonly RenderFrameUploadService m_uploads;
    private readonly RenderLayerCompositor m_compositor;
    private readonly RenderExtensionRegistry m_extensions;
    private readonly GraphicsSettingsState m_graphicsSettings;
    private readonly List<IRenderOverlaySource> m_overlaySources = [];
    private readonly Dictionary<OverlayVersionKey, OverlayVersion> m_overlayVersions = [];
    private RenderContributorSnapshot m_contributorSnapshot = RenderContributorSnapshot.EMPTY;
    private RenderContributorSnapshot m_frameContributors = RenderContributorSnapshot.EMPTY;
    private IRenderOverlaySource[] m_overlaySnapshot = [];
    private IRenderOverlaySource[] m_frameOverlaySources = [];
    private long m_prunedTypeCacheVersion = -1;
    private ulong m_frameIndex;
    private uint m_graphGeneration;
    private RenderExtensionRegistry.RequestProviderGeneration? m_requestProviders;
    private bool m_disposed;
    private RenderRetirementQueue? m_retirement;
    private bool m_frameOpen;
    private RenderRuntimeReloadSession? m_reloadSession;
    private RenderPresentationSize? m_primaryPresentationSize;
    private RenderViewport? m_primaryPresentationViewport;
    private RenderOutputRoute? m_primaryRoute;
    private bool m_primaryModelOutputEnabled = true;

    /// <summary>
    /// Creates a renderer over a borrowed device. Dispose the renderer before the device or type catalog.
    /// </summary>
    /// <param name="types">
    /// Extension types available to rendering.
    /// </param>
    /// <param name="options">
    /// Device and presentation inputs supplied by the application.
    /// </param>
    /// <param name="output">
    /// Optional session request destination that stays connected until this renderer retires.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The contributor sequence contains a null entry or the same contributor more than once.
    /// No rendering generation is registered in this case.
    /// </exception>
    public Renderer(
        TypeCatalog types,
        RendererOptions options,
        RenderOutput? output = null
    ) {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(options);
        m_output = output;
        try
        {
            m_device = options.device ?? throw new ArgumentNullException(nameof(options.device));
            m_diagnostics = options.diagnostics ?? throw new ArgumentNullException(nameof(options.diagnostics));
            RenderResourceLimits resourceLimits = options.resourceLimits ?? new RenderResourceLimits();
            resourceLimits.Validate();
            if (options.contributors is { } contributors)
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
            m_contentScopeProvider = options.contentScopeProvider;
            m_inputSnapshotProvider = options.inputSnapshotProvider;
            m_primaryInputSurfaceSizeProvider = options.primaryInputSurfaceSizeProvider;
            m_primaryPresentationViewportProvider = options.primaryPresentationViewportProvider;
            m_modelOutputTarget = options.modelOutputTarget;
            m_extensions = new RenderExtensionRegistry(types);
            m_graphicsSettings = new GraphicsSettingsState(m_device.capabilities);
            m_resourceService = new RenderResourceService(m_device, m_diagnostics, options.targetArtifacts, resourceLimits);
            m_uploads = new RenderFrameUploadService(m_device, resourceLimits);
            m_compositor = new RenderLayerCompositor(m_device, options.compositionProgramProvider);
            this.targets = new RenderTargetStore(m_device, resourceLimits.targets);
            EnsureActive();
            m_output?.Connect(this);
        }
        catch (Exception failure)
        {
            try
            {
                ReleaseRendering();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Renderer initialization and retirement failed.", failure, cleanup);
            }
            throw;
        }
    }

    /// <summary>
    /// Gets persistent offscreen target services for viewport presentation.
    /// </summary>
    public RenderTargetStore targets { get; }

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
    /// Gets the last published frame statistics, or null when the renderer has no recorded frame.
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
        List<ViewContentItem> items = [];
        foreach (RenderExtensionRegistry.ContentSourceEntry entry in m_extensions.extensions.sources.sources)
        {
            if (context.sourceIDs is { } sourceIDs
                && !sourceIDs.Contains(entry.id, StringComparer.Ordinal)
            ) {
                continue;
            }
            using var sink = new ViewContentSink(items);
            try
            {
                entry.source.Collect(context, sink);
                sink.Commit();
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
        return items.AsReadOnly();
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

    /// <summary>
    /// Releases every runtime rendering generation, persistent target, upload, and GPU resource
    /// owned by this instance.
    /// </summary>
    public void Dispose()
    {
        m_output?.Disconnect(this);
        ReleaseRendering();
    }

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
