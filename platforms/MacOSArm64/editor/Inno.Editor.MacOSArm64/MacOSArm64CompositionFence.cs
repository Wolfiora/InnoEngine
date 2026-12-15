using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64CompositionFence : IAsyncDisposable
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string EVENT_TYPE = KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent;

    private readonly nint m_produced;
    private readonly nint m_consumed;
    private ICompositionImportedGpuSemaphore? m_producedImport;
    private ICompositionImportedGpuSemaphore? m_consumedImport;
    private ulong m_sequence;

    internal MacOSArm64CompositionFence(nint device)
    {
        nint selector = GetSelector("newSharedEvent");
        m_produced = Send(device, selector);
        m_consumed = Send(device, selector);
        if (m_produced == 0 || m_consumed == 0)
        {
            ReleaseEvents();
            throw new NotSupportedException("Metal shared events are unavailable.");
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        try
        {
            try
            {
                if (m_consumedImport is not null)
                {
                    await m_consumedImport.DisposeAsync();
                }
            }
            finally
            {
                if (m_producedImport is not null)
                {
                    await m_producedImport.DisposeAsync();
                }
            }
        }
        finally
        {
            ReleaseEvents();
        }
    }

    internal async Task TransferAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface,
        ICompositionImportedGpuImage image
    ) {
        m_producedImport ??= interop.ImportSemaphore(new PlatformHandle(m_produced, EVENT_TYPE));
        m_consumedImport ??= interop.ImportSemaphore(new PlatformHandle(m_consumed, EVENT_TYPE));
        ulong sequence = checked(++m_sequence);
        SetValue(m_produced, GetSelector("setSignaledValue:"), sequence);
        await surface.UpdateWithTimelineSemaphoresAsync(image, m_producedImport, sequence, m_consumedImport, sequence);

        // Avalonia submits the copy before returning. Only Metal's signal permits source reuse.
        await Task.Run(() =>
        {
            nint wait = GetSelector("waitUntilSignaledValue:timeoutMS:");
            while (!Wait(m_consumed, wait, sequence, 100))
            {
                if (interop.IsLost)
                {
                    throw new InvalidOperationException("The Metal compositor lost its device during frame transfer.");
                }
            }
        });
    }

    private void ReleaseEvents()
    {
        nint release = GetSelector("release");
        SendVoid(m_consumed, release);
        SendVoid(m_produced, release);
    }

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint GetSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(
        nint receiver,
        nint selector
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(
        nint receiver,
        nint selector
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SetValue(
        nint receiver,
        nint selector,
        ulong value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool Wait(
        nint receiver,
        nint selector,
        ulong value,
        ulong milliseconds
    );
}
