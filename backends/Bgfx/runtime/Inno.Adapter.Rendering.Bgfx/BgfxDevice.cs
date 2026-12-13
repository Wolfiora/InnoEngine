using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Inno.Adapter.Platform;
using Inno.Core.Execution;
using Inno.Native.Bgfx;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx;

/// <summary>
/// Implements the sole BGFX device generation, API-thread frame boundary and graph backend.
/// </summary>
public sealed unsafe partial class BgfxDevice : RenderDevice, IRenderDevice, IRenderGraphBackend
{
    private const uint TRANSIENT_CACHE_RETENTION_FRAMES = 8;

    private readonly BgfxProcessDeviceManager m_process;
    private readonly uint m_processGeneration;
    private readonly BgfxNativeModule m_module;
    private readonly int m_apiThreadID;
    private readonly int m_deferredDestroyFrames;
    private readonly bool m_hasPrimarySurface;
    private readonly List<BgfxSurfaceRetirement> m_surfaceRetirements = [];
    private readonly IBgfxSurfaceIntegration? m_surfaceIntegration;
    private readonly Dictionary<ulong, bgfx.TextureHandle> m_persistentTextures = [];
    private readonly Dictionary<ulong, RenderTextureDescriptor> m_persistentTextureDescriptors = [];
    private readonly List<DeferredResource> m_deferredResources = [];
    private readonly Dictionary<ulong, PendingTextureReadback> m_textureReadbacks = [];
    private readonly Dictionary<int, bgfx.TextureHandle> m_graphTextures = [];
    private readonly Dictionary<int, bgfx.TextureHandle> m_transientTextureSlots = [];
    private readonly Dictionary<int, RenderTextureDescriptor> m_transientTextureSlotDescriptors = [];
    private readonly List<PooledTransientTexture> m_transientTexturePool = [];
    private readonly List<bgfx.FrameBufferHandle> m_graphFrameBuffers = [];
    private readonly List<CachedGraphFrameBuffer> m_graphFrameBufferCache = [];
    private RetirementBarrier? m_surfaceRetirementBarrier;
    private ulong m_submissionSequence;
    private uint m_resetFlags;
    private bool m_resetPending;

    private CompiledRenderGraph? m_activeGraph;
    private bgfx.Encoder* m_activeEncoder;
    private ulong m_nextPersistentID = 1;
    private ulong m_nextReadbackID = 1;
    private uint m_backendFrame;
    private int m_activeGraphViewBase;
    private int m_backbufferWidth;
    private int m_backbufferHeight;
    private int m_nextViewID;
    private RenderPresentationSize? m_pendingPresentationSize;
    private bool m_presentationUpdatePending;
    private int m_drawCount;
    private int m_dispatchCount;
    private ulong m_transientTextureAllocationCount;
    private ulong m_transientFrameBufferAllocationCount;
    private bool m_frameOpen;
    private bool m_disposed;
    private bool m_retirementStarted;
    private bool m_retirementComplete;

    /// <summary>
    /// Initializes BGFX and captures immutable device capabilities.
    /// </summary>
    /// <param name="options">
    /// Backend-neutral initialization options.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Another device owns BGFX, this adapter is outside the default load context,
    /// the process has already entered single-threaded mode, or initialization fails.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The requested renderer requires a window, or the window lacks the native surface SPI required by BGFX.
    /// </exception>
    public BgfxDevice(BgfxDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        GraphicsApi? requestedBackend = options.preferredBackend;
        if (options.window is null && requestedBackend != new GraphicsApi(GraphicsApi.NOOP_ID)
            && requestedBackend != new GraphicsApi(GraphicsApi.METAL_ID) && requestedBackend != new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
        ) {
            throw new NotSupportedException("A windowless BGFX device requires an explicit Noop, Metal or Direct3D 11 renderer.");
        }
        PlatformNativeHandles nativeHandles = options.window is null
            ? default
            : options.window is INativeWindowSurface surface
              ? surface.nativeHandles
              : throw new NotSupportedException("BGFX requires a window that implements INativeWindowSurface.");
        m_surfaceIntegration = options.surfaceIntegration;
        BgfxSurfaceDescriptor primarySurface = default;
        if (options.window is not null)
        {
            IBgfxSurfaceIntegration integration = m_surfaceIntegration
                ?? throw new ArgumentException("A windowed BGFX device requires an explicit surface integration.", nameof(options));
            primarySurface = integration.Resolve(nativeHandles, BgfxSurfaceRole.Primary);
            primarySurface.Validate();
        }
        m_apiThreadID = Environment.CurrentManagedThreadId;
        m_deferredDestroyFrames = options.deferredDestroyFrames;
        m_hasPrimarySurface = options.window is not null;
        int pixelWidth = options.backbufferWidth;
        int pixelHeight = options.backbufferHeight;
        this.primaryPresentationSize = m_hasPrimarySurface && pixelWidth > 0 && pixelHeight > 0
                                       ? new RenderPresentationSize(pixelWidth, pixelHeight)
                                       : null;
        m_backbufferWidth = Math.Max(1, pixelWidth);
        m_backbufferHeight = Math.Max(1, pixelHeight);
        m_resetFlags = (uint)(
            (options.verticalSync ? bgfx.ResetFlags.Vsync : bgfx.ResetFlags.None)
            | (options.sRgbBackbuffer && (!m_hasPrimarySurface || primarySurface.supportsSrgbReset)
               ? bgfx.ResetFlags.SrgbBackbuffer
               : bgfx.ResetFlags.None));

        bgfx.RendererType? preferredRenderer = requestedBackend is GraphicsApi backend
                                               ? capabilityMapper.ToNativeRenderer(backend)
                                               : null;
        m_process = BgfxProcessDeviceManager.instance;
        m_processGeneration = m_process.Acquire();
        bool nativeInitialized = false;
        try
        {
            m_module = new BgfxNativeModule();
            if (options.forceSingleThreaded)
            {
                nativeContext.render_frame(0);
                m_process.MarkSingleThreadedEntered(m_processGeneration);
            }

            bgfx.Init init;
            nativeContext.Raw.init_ctor(&init);
            if (preferredRenderer.HasValue)
            {
                init.type = preferredRenderer.Value;
            }

            if (options.window is not null)
            {
                primarySurface.Apply(ref init);
            }
            else
            {
                init.fallback = 0;
            }
            init.resolution.width = m_hasPrimarySurface ? checked((uint)m_backbufferWidth) : 0u;
            init.resolution.height = m_hasPrimarySurface ? checked((uint)m_backbufferHeight) : 0u;
            init.resolution.reset = m_resetFlags;
            if (nativeContext.Raw.init(&init) == 0)
            {
                throw new InvalidOperationException("BGFX device initialization failed.");
            }
            nativeInitialized = true;

            this.capabilities = capabilityMapper.FromNative(nativeContext.Raw.get_caps());
            if (!m_hasPrimarySurface && capabilities.backend != requestedBackend)
            {
                throw new NotSupportedException($"BGFX initialized {capabilities.backend} instead of {requestedBackend}.");
            }
        }
        catch (Exception exception)
        {
            if (m_module is not null)
            {
                try
                {
                    if (nativeInitialized)
                    {
                        nativeContext.shutdown();
                        nativeInitialized = false;
                    }
                    m_module.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    m_process.RetainFailedInitialization(m_processGeneration, m_module, nativeInitialized);
                    throw new AggregateException(
                        "BGFX construction failed and native cleanup remains pending on the process owner.",
                        exception,
                        new RetirementPendingException("BGFX native cleanup must be retried.", cleanupFailure)
                    );
                }
            }
            m_process.Release(m_processGeneration);
            throw;
        }
    }

    /// <summary>
    /// Gets the immutable feature and limit set reported by the active graphics backend.
    /// </summary>
    public GraphicsCapabilities capabilities { get; }

    /// <summary>
    /// Gets whether the primary presentation surface encodes linear color as sRGB.
    /// </summary>
    public bool backbufferIsSrgb => (m_resetFlags & (uint)bgfx.ResetFlags.SrgbBackbuffer) != 0;

    /// <summary>
    /// Gets whether the primary BGFX surface automatically encodes linear RGB to sRGB.
    /// </summary>
    public bool primaryPresentationEncodesSrgb => backbufferIsSrgb;

    /// <summary>
    /// Gets whether both the selected host and active renderer permit additional window surfaces.
    /// </summary>
    public bool supportsAdditionalSurfaces
        => m_surfaceIntegration?.supportsAdditionalSurfaces == true
           && capabilities.Supports(GraphicsCapability.SwapChain);

    /// <summary>
    /// Gets the generation identity that owns this value.
    /// </summary>
    public uint generation => m_disposed ? 0 : m_processGeneration;

    /// <summary>
    /// Gets the current drawable pixel size of the main presentation surface.
    /// </summary>
    public RenderPresentationSize? primaryPresentationSize { get; private set; }

    /// <summary>
    /// Gets the submitted and completed frame counters used for deferred retirement.
    /// </summary>
    public RenderDeviceFrameCounters frameCounters => new(Volatile.Read(ref m_drawCount), Volatile.Read(ref m_dispatchCount));

    /// <summary>
    /// Gets API-thread allocation diagnostics for the current device generation's native transient pools.
    /// </summary>
    public RenderDeviceAllocationCounters? allocationCounters
    {
        get
        {
            EnsureApiThread();
            ObjectDisposedException.ThrowIf(m_disposed || m_retirementStarted, this);
            return new RenderDeviceAllocationCounters(
                generation,
                m_transientTextureAllocationCount,
                m_transientBufferAllocationCount,
                m_transientFrameBufferAllocationCount
            );
        }
    }

    /// <summary>
    /// Gets the last frame number returned by BGFX submission.
    /// </summary>
    public uint backendFrame => m_backendFrame;

    internal int allocatedViewCount => m_nextViewID;
    internal bgfxContext nativeContext => m_module.context;
    internal BgfxCapabilityMapper capabilityMapper { get; } = new();

    internal void RecordDraw(int count = 1) => Interlocked.Add(ref m_drawCount, count);

    internal void RecordDispatch(int count = 1) => Interlocked.Add(ref m_dispatchCount, count);

    private void ValidatePersistentHandle(PersistentTextureHandle texture)
    {
        if (!texture.isValid || GetHandleIdentity(texture).generation != generation)
        {
            throw new ArgumentException("Texture handle belongs to another device generation.", nameof(texture));
        }
    }

    private void ValidatePersistentHandle(RenderSurfaceHandle surface)
    {
        if (!surface.isValid || GetHandleIdentity(surface).generation != generation)
        {
            throw new ArgumentException("Presentation surface handle belongs to another device generation.", nameof(surface));
        }
    }

    private void EnsureFrameSafetyPoint()
    {
        EnsureResourceSafetyPoint();
        if (!m_frameOpen)
        {
            throw new InvalidOperationException("Operation requires an open frame before graph execution.");
        }
    }

    private void EnsureResourceSafetyPoint()
    {
        EnsureApiThread();
        ObjectDisposedException.ThrowIf(m_disposed || m_retirementStarted, this);
        if (m_activeGraph is not null || m_activeEncoder is not null)
        {
            throw new InvalidOperationException("Resource operations require an API-thread point outside graph execution.");
        }
    }

    private void EnsureApiThread()
    {
        if (Environment.CurrentManagedThreadId != m_apiThreadID)
        {
            throw new InvalidOperationException("BGFX API operations must run on the device API thread.");
        }
    }

    private uint PackColor(RenderClearColor color)
    {
        byte r = (byte)(Math.Clamp(color.r, 0f, 1f) * 255f);
        byte g = (byte)(Math.Clamp(color.g, 0f, 1f) * 255f);
        byte b = (byte)(Math.Clamp(color.b, 0f, 1f) * 255f);
        byte a = (byte)(Math.Clamp(color.a, 0f, 1f) * 255f);
        return ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;
    }
}
