using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Editor.Avalonia;
using Inno.Rendering;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64EditorSharedImage : AvaloniaSharedImage
{
    private readonly MacOSArm64SharedTexture m_texture;
    private readonly MacOSArm64CompositionFence m_fence;
    private readonly ulong m_registryID;
    private ICompositionImportedGpuImage? m_import;

    internal MacOSArm64EditorSharedImage(
        BgfxDevice device,
        RenderTextureDescriptor descriptor
    ) {
        nint nativeDevice = device.BorrowNativeContext();
        m_registryID = MacOSArm64MetalDevice.GetRegistryID(nativeDevice);
        m_fence = new MacOSArm64CompositionFence(nativeDevice);
        try
        {
            m_texture = new MacOSArm64SharedTexture(device, descriptor);
        }
        catch
        {
            m_fence.DisposeAsync().GetAwaiter().GetResult();
            throw;
        }
    }

    /// <inheritdoc/>
    public override PersistentTextureHandle texture => m_texture.texture;

    /// <inheritdoc/>
    public override RenderTextureDescriptor descriptor => m_texture.descriptor;

    /// <inheritdoc/>
    public override Task PresentAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface
    ) {
        MacOSArm64MetalDevice.RequireCompositorDevice(interop, m_registryID);
        m_import ??= interop.ImportImage(
            new PlatformHandle(m_texture.surface, KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef),
            new PlatformGraphicsExternalImageProperties
            {
                Width = descriptor.width,
                Height = descriptor.height,
                Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                TopLeftOrigin = true
            }
        );
        return m_fence.TransferAsync(interop, surface, m_import);
    }

    /// <inheritdoc/>
    public override Task RetireAsync(Task presentation)
        => m_texture.RetireWithCompositorAsync(presentation, ReleaseImportsAsync);

    private async Task ReleaseImportsAsync()
    {
        try
        {
            if (m_import is not null)
            {
                await m_import.DisposeAsync();
            }
        }
        finally
        {
            await m_fence.DisposeAsync();
        }
    }
}
