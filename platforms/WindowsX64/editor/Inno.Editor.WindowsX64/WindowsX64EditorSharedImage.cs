using System;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Editor.Avalonia;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64EditorSharedImage : AvaloniaSharedImage
{
    private const uint PRODUCER_KEY = 0;
    private const uint COMPOSITOR_KEY = 1;
    private readonly BgfxDevice m_device;
    private readonly WindowsX64EditorD3D11Texture m_native;
    private ICompositionImportedGpuImage? m_import;
    private bool m_producerOwnsMutex;

    internal WindowsX64EditorSharedImage(
        BgfxDevice device,
        RenderTextureDescriptor source
    ) {
        if (device.capabilities.backend != new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
            || source.dimension != RenderTextureDimension.Texture2D
            || source.sampleCount != 1
            || source.arrayLayers != 1
            || source.mipCount != 1
            || source.format is not (RenderTextureFormat.RGBA8 or RenderTextureFormat.RGBA8Srgb)
        ) {
            throw new NotSupportedException("The Windows Avalonia viewport requires a single-sampled D3D11 RGBA8 image.");
        }
        m_device = device;
        // Match the source descriptor for BGFX's copy. D3D11 copies bytes unchanged
        // within the RGBA8 format family, and Avalonia imports them through a UNORM view.
        this.descriptor = new RenderTextureDescriptor(source.width, source.height, source.format, RenderTextureUsage.CopyDestination);
        m_native = new WindowsX64EditorD3D11Texture(device.BorrowNativeContext(), descriptor);
        try
        {
            this.texture = device.ImportExternalTexture(descriptor, "Avalonia D3D11 shared image", m_native.texture);
        }
        catch
        {
            m_native.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override PersistentTextureHandle texture { get; }

    /// <inheritdoc/>
    public override RenderTextureDescriptor descriptor { get; }

    /// <inheritdoc/>
    public override bool TryBeginCopy()
    {
        // A skipped but completed copy still owns the producer key. The presenter can
        // reuse that slot once its fence has completed, without handing it to Avalonia.
        m_producerOwnsMutex = m_producerOwnsMutex || m_native.TryAcquire(PRODUCER_KEY);
        return m_producerOwnsMutex;
    }

    /// <inheritdoc/>
    public override Task PresentAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface
    ) {
        if (!m_producerOwnsMutex)
        {
            throw new InvalidOperationException("The renderer must acquire the shared image before presenting it.");
        }
        m_import ??= interop.ImportImage(
            new PlatformHandle(m_native.sharedHandle, KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle),
            new PlatformGraphicsExternalImageProperties
            {
                Width = descriptor.width,
                Height = descriptor.height,
                Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                TopLeftOrigin = true
            }
        );
        // Avalonia calls PresentAsync only after the BGFX copy's 1×1 fence completes.
        // Import and update are queued together before the surface can retire.
        m_native.Release(COMPOSITOR_KEY);
        m_producerOwnsMutex = false;
        return surface.UpdateWithKeyedMutexAsync(m_import, COMPOSITOR_KEY, PRODUCER_KEY);
    }

    /// <inheritdoc/>
    public override Task RetireAsync(Task presentation)
    {
        Task rendererRetirement = m_device.DestroyExternalTextureAsync(texture);
        return ReleaseAsync(rendererRetirement, presentation);
    }

    private async Task ReleaseAsync(
        Task rendererRetirement,
        Task presentation
    ) {
        // BGFX borrows the COM pointer until the render thread processes destruction.
        await rendererRetirement;
        try
        {
            try
            {
                await presentation;
            }
            finally
            {
                if (m_import is not null)
                {
                    await m_import.DisposeAsync();
                }
            }
        }
        finally
        {
            try
            {
                if (m_producerOwnsMutex)
                {
                    m_native.Release(PRODUCER_KEY);
                }
            }
            finally
            {
                m_native.Dispose();
            }
        }
    }
}
