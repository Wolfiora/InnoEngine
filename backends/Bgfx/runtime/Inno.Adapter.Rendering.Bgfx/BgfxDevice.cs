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
    private const uint C_TRANSIENT_CACHE_RETENTION_FRAMES = 8;

    private static int s_nextGeneration;

    private readonly BgfxProcessDeviceLease m_processLease;
    private readonly int m_apiThreadID;
    private readonly int m_deferredDestroyFrames;
    private readonly bool m_hasPrimarySurface;
    private readonly List<BgfxSurfaceRetirement> m_surfaceRetirements = [];
    private readonly IBgfxSurfaceIntegration? m_surfaceIntegration;
    private readonly IBgfxWindowlessDevice? m_windowlessDevice;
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
    /// Thrown when another BGFX device is active or initialization fails.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The selected window does not expose the native surface SPI required by BGFX, or BGFX did not adopt the
    /// supplied windowless device.
    /// </exception>
    public BgfxDevice(BgfxDeviceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.createWindowlessDevice is not null && options.window is not null)
        {
            throw new ArgumentException("A windowless BGFX device cannot be combined with a window.", nameof(options));
        }
        if (options.window is null
            && options.preferredBackend == GraphicsApi.direct3D11
            && options.createWindowlessDevice is null
        ) {
            throw new NotSupportedException(
                "Windowless Direct3D 11 requires an explicitly selected hardware device; BGFX device fallback is disabled."
            );
        }
        PlatformNativeHandles nativeHandles = options.window is null
            ? default
            : options.window is INativeWindowSurface surface
              ? surface.nativeHandles
              : throw new NotSupportedException("BGFX requires a window that implements INativeWindowSurface.");
        m_surfaceIntegration = options.surfaceIntegration;
        BgfxSurfaceDescriptor primarySurface = options.window is null
            ? default
            : BgfxSurfaceBinding.Validate(
                (m_surfaceIntegration
                 ?? throw new ArgumentException("A windowed BGFX device requires an explicit surface integration.", nameof(options)))
                    .Resolve(nativeHandles, BgfxSurfaceRole.Primary)
            );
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

        GraphicsApi? resolvedBackend = options.preferredBackend;
        bgfx.RendererType? preferredRenderer = null;
        if (resolvedBackend is GraphicsApi backend)
        {
            preferredRenderer = BgfxCapabilityMapper.ToNativeRenderer(backend);
        }
        m_processLease = BgfxProcessDeviceLease.Acquire(options.forceSingleThreaded);
        bool nativeInitialized = false;
        try
        {
            if (options.forceSingleThreaded)
            {
                bgfx.render_frame(0);
                m_processLease.MarkSingleThreadedEntered();
            }

            if (options.createWindowlessDevice is not null)
            {
                m_windowlessDevice = options.createWindowlessDevice()
                                     ?? throw new InvalidOperationException("The windowless device factory returned null.");
                if (options.preferredBackend is GraphicsApi requested && requested != m_windowlessDevice.backend
                    || m_windowlessDevice.nativeDevice == 0
                ) {
                    throw new ArgumentException(
                        "A windowless BGFX device requires a valid native device and a matching backend.",
                        nameof(options)
                    );
                }
                resolvedBackend ??= m_windowlessDevice.backend;
                preferredRenderer ??= BgfxCapabilityMapper.ToNativeRenderer(resolvedBackend.Value);
            }

            bgfx.Init init;
            bgfx.Raw.init_ctor(&init);
            if (preferredRenderer.HasValue)
            {
                init.type = preferredRenderer.Value;
            }

            if (options.window is not null)
            {
                BgfxSurfaceBinding.Apply(ref init, primarySurface);
            }
            if (m_windowlessDevice is not null)
            {
                // BGFX adopts the selected device; no default framebuffer or presentation surface is supplied.
                init.fallback = 0;
                init.platformData.context = (void*)m_windowlessDevice.nativeDevice;
            }
            // Windowless products render only into explicit offscreen targets.
            init.resolution.width = m_hasPrimarySurface ? checked((uint)m_backbufferWidth) : 0u;
            init.resolution.height = m_hasPrimarySurface ? checked((uint)m_backbufferHeight) : 0u;
            init.resolution.reset = m_resetFlags;
            if (bgfx.Raw.init(&init) == 0)
            {
                throw new InvalidOperationException("BGFX device initialization failed.");
            }
            nativeInitialized = true;

            this.generation = unchecked((uint)Interlocked.Increment(ref s_nextGeneration));
            if (generation == 0)
            {
                this.generation = unchecked((uint)Interlocked.Increment(ref s_nextGeneration));
            }

            bgfx.Caps* caps = bgfx.Raw.get_caps();
            this.capabilities = BgfxCapabilityMapper.FromNative(caps);
            if (!m_hasPrimarySurface
                && resolvedBackend is GraphicsApi requiredBackend
                && capabilities.backend != requiredBackend
            ) {
                throw new NotSupportedException(
                    $"BGFX initialized {capabilities.backend} instead of the required {requiredBackend} renderer."
                );
            }
            if (m_windowlessDevice is not null
                && (capabilities.backend != m_windowlessDevice.backend
                    || bgfx.Raw.get_internal_data()->context != (void*)m_windowlessDevice.nativeDevice)
            ) {
                throw new NotSupportedException(
                    $"BGFX initialized {capabilities.backend} without adopting the supplied {m_windowlessDevice.backend} device."
                );
            }
            ushort? requiredAdapterVendor = options.requiredAdapterVendor ?? m_windowlessDevice?.vendorID;
            if (requiredAdapterVendor is ushort vendor)
            {
                bool adapterMatches = m_windowlessDevice is not null
                                      ? m_windowlessDevice.vendorID == vendor && vendor != 0
                                      : caps->vendorId == vendor && caps->deviceId != 0;
                if (resolvedBackend != capabilities.backend || !adapterMatches)
                {
                    string actualAdapter = m_windowlessDevice is not null
                                           ? $"external device vendor {m_windowlessDevice.vendorID:x4}"
                                           : $"adapter {caps->vendorId:x4}:{caps->deviceId:x4}";
                    throw new NotSupportedException(
                        $"BGFX initialized {capabilities.backend} on {actualAdapter}; "
                        + $"required {resolvedBackend} on vendor {vendor:x4}."
                    );
                }
            }
        }
        catch (Exception exception)
        {
            if (nativeInitialized)
            {
                try
                {
                    bgfx.shutdown();
                }
                catch (Exception shutdownFailure)
                {
                    m_processLease.RetainFailedInitialization(
                        bgfx.shutdown,
                        shutdownComplete: false,
                        dependent: m_windowlessDevice
                    );
                    throw new AggregateException(
                        "BGFX construction failed and native shutdown remains pending on the process lease.",
                        exception,
                        new RetirementPendingException(
                            "BGFX native shutdown must be retried before releasing its device.",
                            shutdownFailure
                        )
                    );
                }
            }
            if (m_windowlessDevice is not null)
            {
                try
                {
                    m_windowlessDevice.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    m_processLease.RetainFailedInitialization(
                        null,
                        shutdownComplete: true,
                        dependent: m_windowlessDevice
                    );
                    throw new AggregateException(
                        "BGFX construction failed and its dependent device cleanup remains pending on the process lease.",
                        exception,
                        new RetirementPendingException(
                            "The adopted device must be released before reusing the BGFX process lease.",
                            cleanupFailure
                        )
                    );
                }
            }
            m_processLease.Dispose();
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
    public uint generation { get; private set; }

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
        EnsureApiThread();
        ObjectDisposedException.ThrowIf(m_disposed || m_retirementStarted, this);
        if (!m_frameOpen || m_activeGraph is not null || m_activeEncoder is not null)
        {
            throw new InvalidOperationException("Operation requires an open frame before graph execution.");
        }
    }

    private void EnsureApiThread()
    {
        if (Environment.CurrentManagedThreadId != m_apiThreadID)
        {
            throw new InvalidOperationException("BGFX API operations must run on the device API thread.");
        }
    }

    private static uint PackColor(RenderClearColor color)
    {
        byte r = (byte)(Math.Clamp(color.r, 0f, 1f) * 255f);
        byte g = (byte)(Math.Clamp(color.g, 0f, 1f) * 255f);
        byte b = (byte)(Math.Clamp(color.b, 0f, 1f) * 255f);
        byte a = (byte)(Math.Clamp(color.a, 0f, 1f) * 255f);
        return ((uint)r << 24) | ((uint)g << 16) | ((uint)b << 8) | a;
    }

    private static void AttemptCleanup(
        Action cleanup,
        List<Exception> failures
    ) {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }
}
