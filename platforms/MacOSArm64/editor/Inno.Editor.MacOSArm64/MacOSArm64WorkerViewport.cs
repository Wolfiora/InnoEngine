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
    private const int MAX_RECEIVE = 5;

    private readonly MacOSArm64RemoteLayer m_remote;
    private Task? m_transfer;
    private AvaloniaViewportComposition? m_target;
    private (Guid sessionID, long generation) m_identity;
    private bool m_presented;
    private string? m_error;

    internal MacOSArm64WorkerViewport(string viewportID)
    {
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
            return transferBelongsToTarget && m_presented;
        }
        ObserveTransfer();
        if (!transferBelongsToTarget)
        {
            m_identity = identity;
            m_target = composition;
            m_presented = false;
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
            return m_presented && m_error is null;
        }
        try
        {
            using var pending = new PendingImage(m_remote, m_identity);
            if (m_error is not null || pending.image is null)
            {
                return m_presented && m_error is null;
            }
            ICompositionGpuInterop interop = composition.interop.GetAwaiter().GetResult()
                                             ?? throw new NotSupportedException("Metal GPU composition is unavailable.");
            if (!interop.SupportedSemaphoreTypes.Contains(EVENT_TYPE, StringComparer.Ordinal)
                || !interop.GetSynchronizationCapabilities(IMAGE_TYPE)
                    .HasFlag(CompositionGpuImportedImageSynchronizationCapabilities.TimelineSemaphores)
            ) {
                throw new NotSupportedException("The compositor does not support IOSurface timeline synchronization.");
            }
            m_transfer = composition.TransferAsync(surface => TransferAsync(interop, surface, pending.Take()));
        }
        catch (Exception exception)
        {
            m_error = $"Play viewport unavailable: {exception.Message}";
            return false;
        }
        return m_presented;
    }

    /// <inheritdoc/>
    public override void Hide()
    {
        ObserveTransfer();
        using var pending = new PendingImage(m_remote, default);
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        Hide();
        m_identity = default;
        m_target = null;
        m_presented = false;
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
            m_presented = m_target is not null;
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
            var producer = new MacOSArm64MetalDeviceID(image.registryID);
            producer.RequireCompositorDevice(interop);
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
            try
            {
                for (int index = 0; index < MAX_RECEIVE && remote.Receive() is { } incoming; index++)
                {
                    if (incoming.identity != identity)
                    {
                        incoming.Dispose();
                        continue;
                    }
                    image?.Dispose();
                    this.image = incoming;
                }
            }
            catch
            {
                Dispose();
                throw;
            }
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
