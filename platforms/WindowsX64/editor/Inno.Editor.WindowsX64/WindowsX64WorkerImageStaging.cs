using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Core.Jobs;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64WorkerImageStaging : IAsyncDisposable
{
    private const uint PRODUCER_KEY = 0;
    private const uint CONSUMER_KEY = 1;
    private const string GLOBAL_IMAGE = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
    private const string NT_IMAGE = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle;

    private readonly ulong m_adapterID;
    private readonly ICompositionGpuInterop m_interop;
    private readonly bool m_useNtHandle;
    private WindowsX64D3D11Device? m_device;
    private WindowsX64EditorD3D11Texture? m_texture;
    private ICompositionImportedGpuImage? m_import;
    private (int width, int height) m_size;

    private WindowsX64WorkerImageStaging(
        ulong adapterID,
        ICompositionGpuInterop interop,
        bool useNtHandle
    ) {
        m_interop = interop;
        m_useNtHandle = useNtHandle;
        m_adapterID = adapterID;
        this.transfer = new PresentationTransfer(adapterID, PresentationTransferFeatures.SharedRgba8WithTimelineRelease);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await ReleaseImageAsync();
        }
        finally
        {
            m_device?.Dispose();
        }
    }

    internal async Task PresentAsync(
        CompositionDrawingSurface surface,
        WindowsX64WorkerFrames.Image[] images
    ) {
        PresentationFrame frame = images[^1].frame;
        if (GetUnavailableReason(frame.transfer) is { } reason)
        {
            throw new NotSupportedException(reason);
        }
        if (m_size != (frame.pixelWidth, frame.pixelHeight))
        {
            await ReleaseImageAsync();
            RenderTextureDescriptor descriptor = Describe(frame.pixelWidth, frame.pixelHeight);
            m_texture = await JobResourceManager.instance.RunAsync(() =>
            {
                if (m_device is null)
                {
                    m_device = WindowsX64D3D11Device.Create(m_adapterID);
                    if (device.adapterID != m_adapterID)
                    {
                        throw new NotSupportedException("The receiver D3D11 device does not match the compositor adapter.");
                    }
                    VerifySharedResources();
                }
                return new WindowsX64EditorD3D11Texture(device.device, descriptor, m_useNtHandle);
            });
            m_import = m_texture.Import(m_interop, descriptor);
            m_size = (frame.pixelWidth, frame.pixelHeight);
        }

        // One transfer per viewport owns this private D3D context. Neither the
        // dispatcher nor the simulation thread waits on a driver or GPU fence.
        await JobResourceManager.instance.RunAsync(() =>
        {
            foreach (WindowsX64WorkerFrames.Image image in images)
            {
                // Older offers still own producer slots. Return them without copying stale pixels.
                Consume(image, ReferenceEquals(image, images[^1]) ? m_texture : null);
            }
        });
        await surface.UpdateWithKeyedMutexAsync(m_import!, CONSUMER_KEY, PRODUCER_KEY);
    }

    internal static (WindowsX64WorkerImageStaging? staging, string? unavailableReason) Query(ICompositionGpuInterop? interop)
    {
        if (interop is null)
        {
            return (null, "Windows D3D11 presentation unavailable: the compositor exposes no GPU interop.");
        }
        try
        {
            return (Create(interop), null);
        }
        catch (Exception exception) when (
            exception is NotSupportedException or ExternalException or DllNotFoundException or InvalidOperationException
            or EntryPointNotFoundException or ArgumentOutOfRangeException
        )
        {
            return (null, $"Windows D3D11 presentation unavailable: {exception.Message}");
        }
    }

    private PresentationTransfer transfer { get; }

    private WindowsX64D3D11Device device
        => m_device ?? throw new InvalidOperationException("The viewport receiver has not been initialized.");

    private string? GetUnavailableReason(PresentationTransfer offer)
        => m_interop.IsLost
           ? "Windows D3D11 presentation unavailable: the compositor lost its device."
           : !transfer.Accepts(offer)
             ? "Windows D3D11 presentation unavailable: the worker adapter or transfer profile does not match the compositor."
             : null;

    private async ValueTask ReleaseImageAsync()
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
            m_import = null;
            m_texture?.Dispose();
            m_texture = null;
            m_size = default;
        }
    }

    private void VerifySharedResources()
    {
        using var texture = new WindowsX64EditorD3D11Texture(device.device, Describe(1, 1), useNtHandle: true);
        nint imported = 0;
        nint fence = 0;
        nint openedFence = 0;
        try
        {
            imported = device.OpenTexture(texture.sharedHandle);
            fence = device.CreateFence();
            using Microsoft.Win32.SafeHandles.SafeFileHandle handle = WindowsX64D3D11Device.ShareFence(fence);
            openedFence = device.OpenFence(handle.DangerousGetHandle());
        }
        finally
        {
            WindowsX64D3D11Device.Release(ref openedFence);
            WindowsX64D3D11Device.Release(ref fence);
            WindowsX64D3D11Device.Release(ref imported);
        }
    }

    private void Consume(
        WindowsX64WorkerFrames.Image image,
        WindowsX64EditorD3D11Texture? destination
    ) {
        nint source = 0;
        nint mutex = 0;
        nint fence = 0;
        try
        {
            fence = device.OpenFence(image.fence.DangerousGetHandle());
            WindowsX64D3D11Device.AwaitFence(fence, image.ready);
            source = device.OpenTexture(image.texture.DangerousGetHandle());
            WindowsX64EditorD3D11Texture.ValidateShared(source, image.frame.pixelWidth, image.frame.pixelHeight);
            mutex = WindowsX64EditorD3D11Texture.OpenMutex(source);
            if (WindowsX64D3D11Device.ReadFence(fence) != image.ready
                || !WindowsX64EditorD3D11Texture.TryAcquire(mutex, CONSUMER_KEY)
            ) {
                throw new InvalidOperationException("The Play worker shared image is not available at its declared fence.");
            }
            try
            {
                if (destination is not null)
                {
                    Copy(destination, source);
                }
            }
            finally
            {
                WindowsX64EditorD3D11Texture.Release(mutex, PRODUCER_KEY);
            }
            device.Signal(fence, image.released);
            device.Flush();
            WindowsX64D3D11Device.AwaitFence(fence, image.released);
        }
        finally
        {
            WindowsX64D3D11Device.Release(ref fence);
            WindowsX64D3D11Device.Release(ref mutex);
            WindowsX64D3D11Device.Release(ref source);
        }
    }

    private void Copy(
        WindowsX64EditorD3D11Texture destination,
        nint source
    ) {
        if (!destination.TryAcquire(PRODUCER_KEY))
        {
            throw new InvalidOperationException("The Editor staging image is already in use.");
        }
        try
        {
            device.Copy(destination.texture, source);
        }
        finally
        {
            destination.Release(CONSUMER_KEY);
        }
    }

    private static WindowsX64WorkerImageStaging Create(ICompositionGpuInterop interop)
    {
        if (interop.IsLost || interop.DeviceLuid is not { Length: sizeof(ulong) } luid)
        {
            throw new NotSupportedException("The Windows compositor does not expose an active graphics adapter LUID.");
        }
        bool global = Supports(GLOBAL_IMAGE);
        bool nt = Supports(NT_IMAGE);
        if (!global && !nt)
        {
            throw new NotSupportedException("The Windows compositor does not support D3D11 keyed-mutex composition.");
        }
        ulong adapterID = BinaryPrimitives.ReadUInt64LittleEndian(luid);
        if (adapterID == 0)
        {
            throw new NotSupportedException("The Windows compositor exposes an invalid graphics adapter LUID.");
        }
        return new WindowsX64WorkerImageStaging(adapterID, interop, useNtHandle: !global);

        bool Supports(string image)
            => interop.SupportedImageHandleTypes.Contains(image, StringComparer.Ordinal)
               && interop.GetSynchronizationCapabilities(image)
                   .HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.KeyedMutex);
    }

    private static RenderTextureDescriptor Describe(
        int width,
        int height
    ) => new(width, height, RenderTextureFormat.RGBA8, RenderTextureUsage.CopyDestination);
}
