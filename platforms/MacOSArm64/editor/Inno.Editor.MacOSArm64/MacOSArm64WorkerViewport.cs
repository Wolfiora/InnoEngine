using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64WorkerViewport : AvaloniaWorkerOutput
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string METAL = "/System/Library/Frameworks/Metal.framework/Metal";
    private const string IMAGE_TYPE = KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef;
    private const string EVENT_TYPE = KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent;

    private readonly MacOSArm64RemoteLayer m_remote;
    private readonly string m_viewportID;
    private Task? m_transfer;
    private PresentationFrame m_pendingFrame;
    private AvaloniaViewportComposition? m_target;
    private (Guid sessionID, long generation) m_identity;
    private PresentationFrame? m_presentedFrame;
    private string? m_error;

    internal MacOSArm64WorkerViewport(string viewportID)
    {
        m_viewportID = viewportID;
        m_remote = new MacOSArm64RemoteLayer(viewportID);
        try
        {
            m_remote.Register();
        }
        catch
        {
            m_remote.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override bool usesComposition => true;

    /// <inheritdoc/>
    public override PresentationFrame? presentedFrame => m_presentedFrame;

    /// <inheritdoc/>
    public override string? unavailableReason => m_error;

    /// <inheritdoc/>
    public override bool TryPresent(
        Window window,
        PresentationViewportAttachment attachment,
        AvaloniaViewportComposition? composition
    ) {
        ArgumentNullException.ThrowIfNull(composition);
        (Guid sessionID, long generation) identity = (attachment.output.sessionID, attachment.workerGeneration);
        bool transferBelongsToTarget = m_identity == identity && m_target == composition;
        if (m_transfer is { IsCompleted: false })
        {
            return transferBelongsToTarget && m_presentedFrame.HasValue;
        }
        ObserveTransfer();
        if (!transferBelongsToTarget)
        {
            m_identity = identity;
            m_target = composition;
            m_presentedFrame = null;
            m_error = null;
        }
        return Refresh();
    }

    /// <inheritdoc/>
    public override bool Refresh()
    {
        ObserveTransfer();
        if (m_target is not { } composition)
        {
            return false;
        }
        if (m_transfer is not null || !composition.interop.IsCompleted)
        {
            return m_presentedFrame.HasValue && m_error is null;
        }
        try
        {
            using var pending = new PendingImage(m_remote, m_identity);
            if (m_error is not null)
            {
                return false;
            }
            ICompositionGpuInterop interop = composition.interop.GetAwaiter().GetResult()
                                             ?? throw new NotSupportedException("Metal GPU composition is unavailable.");
            if (interop.IsLost)
            {
                throw new InvalidOperationException("The Metal compositor lost its device.");
            }
            if (!interop.SupportedImageHandleTypes.Contains(IMAGE_TYPE, StringComparer.Ordinal))
            {
                throw new NotSupportedException("The compositor does not support IOSurface image import.");
            }
            if (!interop.SupportedSemaphoreTypes.Contains(EVENT_TYPE, StringComparer.Ordinal)
                || !interop.GetSynchronizationCapabilities(IMAGE_TYPE)
                    .HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.TimelineSemaphores)
            ) {
                throw new NotSupportedException("The compositor does not support IOSurface timeline synchronization.");
            }
            if (pending.image is not { } image)
            {
                return m_presentedFrame.HasValue;
            }
            var receiver = new PresentationTransfer(
                MacOSArm64MetalDeviceID.ReadCompositor(interop).value,
                PresentationTransferFeatures.SharedRgba8WithTimelineRelease
            );
            if (!receiver.Accepts(image.transfer))
            {
                throw new NotSupportedException("Incompatible Play GPU, surface format or synchronization profile.");
            }
            m_pendingFrame = new PresentationFrame(
                new PresentationOutputAddress(image.identity.sessionID, m_viewportID),
                image.identity.generation,
                image.frame.resourceEpoch,
                image.frame.frameSequence,
                image.width,
                image.height,
                image.transfer
            );
            m_transfer = composition.TransferAsync(surface => TransferAsync(interop, surface, pending.Take()));
        }
        catch (Exception exception)
        {
            m_error = $"Play viewport unavailable: {exception.Message}";
            return false;
        }
        return m_presentedFrame.HasValue;
    }

    /// <inheritdoc/>
    public override void Hide()
    {
        ObserveTransfer();
        m_remote.TakeLatest(default)?.Dispose();
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        Hide();
        m_identity = default;
        m_target = null;
        m_presentedFrame = null;
        m_error = null;
    }

    /// <inheritdoc/>
    public override async Task RetireAsync()
    {
        if (m_transfer is not null)
        {
            try
            {
                await m_transfer;
            }
            catch (Exception)
            {
                // ObserveTransfer reports the failed transfer.
            }
        }
        Detach();
    }

    /// <inheritdoc/>
    public override void Dispose() => m_remote.Dispose();

    private void ObserveTransfer()
    {
        if (m_transfer is not { IsCompleted: true } transfer)
        {
            return;
        }
        m_transfer = null;
        try
        {
            transfer.GetAwaiter().GetResult();
            m_presentedFrame = m_target is null ? null : m_pendingFrame;
        }
        catch (Exception exception)
        {
            m_error = $"Play viewport unavailable: {exception.Message}";
        }
    }

    private static async Task TransferAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface,
        MacOSArm64RemoteLayer.Image image
    ) {
        using (image)
        {
            var producer = new MacOSArm64MetalDeviceID(image.transfer.adapterID);
            nint device = CreateDefaultDevice();
            try
            {
                if (MacOSArm64MetalDeviceID.Read(device) != producer)
                {
                    throw new NotSupportedException("The Metal synchronization device does not match the worker GPU.");
                }
                await using var fence = new MacOSArm64CompositionFence(device);
                await using ICompositionImportedGpuImage shared = interop.ImportImage(
                    new PlatformHandle(image.contents, IMAGE_TYPE),
                    new PlatformGraphicsExternalImageProperties
                    {
                        Width = image.width,
                        Height = image.height,
                        Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                        TopLeftOrigin = true
                    }
                );
                await fence.TransferAsync(interop, surface, shared);
            }
            finally
            {
                SendVoid(device, Select("release"));
            }
        }
    }

    [DllImport(METAL, EntryPoint = "MTLCreateSystemDefaultDevice")]
    private static extern nint CreateDefaultDevice();

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint Select([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(
        nint receiver,
        nint selector
    );

    private sealed class PendingImage : IDisposable
    {
        internal PendingImage(
            MacOSArm64RemoteLayer remote,
            (Guid sessionID, long generation) identity
        ) {
            this.image = remote.TakeLatest(identity);
        }

        /// <inheritdoc/>
        public void Dispose() => image?.Dispose();

        internal MacOSArm64RemoteLayer.Image? image { get; private set; }

        internal MacOSArm64RemoteLayer.Image Take()
        {
            MacOSArm64RemoteLayer.Image result = image!;
            image = null;
            return result;
        }
    }
}
