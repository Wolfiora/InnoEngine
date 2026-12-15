using System;
using System.Buffers.Binary;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Rendering;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64WorkerImageStaging : IDisposable
{
    private const uint PRODUCER_KEY = 0;
    private const uint CONSUMER_KEY = 1;
    private const string GLOBAL_IMAGE = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureGlobalSharedHandle;
    private const string NT_IMAGE = KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle;

    private readonly WindowsX64D3D11Device m_device;
    private readonly ICompositionGpuInterop m_interop;
    private readonly bool m_useNtHandle;

    private WindowsX64WorkerImageStaging(
        WindowsX64D3D11Device device,
        ICompositionGpuInterop interop,
        bool useNtHandle
    ) {
        m_device = device;
        m_interop = interop;
        m_useNtHandle = useNtHandle;
        VerifySharedResources();
        this.transfer = new PresentationTransfer(device.adapterID, PresentationTransferFeatures.SharedRgba8WithTimelineRelease);
    }

    /// <inheritdoc/>
    public void Dispose() => m_device.Dispose();

    internal PresentationTransfer transfer { get; }

    internal string? GetUnavailableReason(PresentationTransfer offer)
        => m_interop.IsLost
           ? "Windows D3D11 presentation unavailable: the compositor lost its device."
           : !transfer.Accepts(offer)
             ? "Windows D3D11 presentation unavailable: the worker adapter or transfer profile does not match the compositor."
             : null;

    internal async Task PresentAsync(
        CompositionDrawingSurface surface,
        PresentationFrame frame,
        nint textureHandle,
        nint fenceHandle,
        ulong ready,
        ulong released
    ) {
        if (GetUnavailableReason(frame.transfer) is { } reason)
        {
            throw new NotSupportedException(reason);
        }
        if (ready == 0 || ready == ulong.MaxValue || released != ready + 1)
        {
            throw new ArgumentException("The Play image has invalid fence values.", nameof(ready));
        }

        RenderTextureDescriptor descriptor = Describe(frame.pixelWidth, frame.pixelHeight);
        using var staging = new WindowsX64EditorD3D11Texture(m_device.device, descriptor, m_useNtHandle);
        await using ICompositionImportedGpuImage imported = staging.Import(m_interop, descriptor);

        // The Editor device copies into its own keyed-mutex image; Avalonia never owns the worker's fence or texture.
        nint fence = CopyWorkerImage(staging, descriptor, textureHandle, fenceHandle, ready, released);
        try
        {
            await surface.UpdateWithKeyedMutexAsync(imported, CONSUMER_KEY, PRODUCER_KEY);
        }
        finally
        {
            try
            {
                WindowsX64D3D11Device.AwaitFence(fence, released);
            }
            finally
            {
                WindowsX64D3D11Device.Release(ref fence);
            }
        }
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

    private void VerifySharedResources()
    {
        using var texture = new WindowsX64EditorD3D11Texture(m_device.device, Describe(1, 1), useNtHandle: true);
        nint imported = 0;
        nint fence = 0;
        nint openedFence = 0;
        try
        {
            imported = m_device.OpenTexture(texture.sharedHandle);
            fence = m_device.CreateFence();
            using Microsoft.Win32.SafeHandles.SafeFileHandle handle = WindowsX64D3D11Device.ShareFence(fence);
            openedFence = m_device.OpenFence(handle.DangerousGetHandle());
        }
        finally
        {
            WindowsX64D3D11Device.Release(ref openedFence);
            WindowsX64D3D11Device.Release(ref fence);
            WindowsX64D3D11Device.Release(ref imported);
        }
    }

    private nint CopyWorkerImage(
        WindowsX64EditorD3D11Texture staging,
        RenderTextureDescriptor descriptor,
        nint textureHandle,
        nint fenceHandle,
        ulong ready,
        ulong released
    ) {
        nint source = 0;
        nint mutex = 0;
        nint fence = 0;
        bool sourceAcquired = false;
        bool stagingAcquired = false;
        try
        {
            source = m_device.OpenTexture(textureHandle);
            WindowsX64EditorD3D11Texture.ValidateShared(source, descriptor.width, descriptor.height);
            mutex = WindowsX64EditorD3D11Texture.OpenMutex(source);
            fence = m_device.OpenFence(fenceHandle);
            ulong completed = WindowsX64D3D11Device.ReadFence(fence);
            if (completed != ready || !(sourceAcquired = WindowsX64EditorD3D11Texture.TryAcquire(mutex, CONSUMER_KEY)))
            {
                throw new InvalidOperationException("The Play worker published a D3D11 texture before its copy completed.");
            }
            stagingAcquired = staging.TryAcquire(PRODUCER_KEY);
            if (!stagingAcquired)
            {
                throw new InvalidOperationException("The Editor staging image is already in use.");
            }

            m_device.Wait(fence, ready);
            m_device.Copy(staging.texture, source);
            m_device.Signal(fence, released);
            WindowsX64EditorD3D11Texture.Release(mutex, PRODUCER_KEY);
            sourceAcquired = false;
            staging.Release(CONSUMER_KEY);
            stagingAcquired = false;
            m_device.Flush();
            nint result = fence;
            fence = 0;
            return result;
        }
        finally
        {
            try
            {
                if (sourceAcquired)
                {
                    WindowsX64EditorD3D11Texture.Release(mutex, PRODUCER_KEY);
                }
            }
            finally
            {
                try
                {
                    if (stagingAcquired)
                    {
                        staging.Release(PRODUCER_KEY);
                    }
                }
                finally
                {
                    WindowsX64D3D11Device.Release(ref fence);
                    WindowsX64D3D11Device.Release(ref mutex);
                    WindowsX64D3D11Device.Release(ref source);
                }
            }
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
        WindowsX64D3D11Device device = WindowsX64D3D11Device.Create(adapterID);
        try
        {
            if (device.adapterID != adapterID)
            {
                throw new NotSupportedException("The receiver D3D11 device does not match the compositor adapter.");
            }
            return new WindowsX64WorkerImageStaging(device, interop, useNtHandle: !global);
        }
        catch
        {
            device.Dispose();
            throw;
        }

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
