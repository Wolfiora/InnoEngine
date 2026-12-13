using System;
using Inno.Adapter.Platform;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Editor.Avalonia;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64ExecutionSurface : AvaloniaExecutionSurface
{
    private readonly MacOSArm64RemoteLayer m_remote = new();
    private readonly nint m_client;
    private readonly IDisposable? m_owner;
    private BgfxDevice? m_submitted;
    private bool m_first = true;
    private bool m_disposed;

    internal MacOSArm64ExecutionSurface(
        Guid sessionID,
        long generation
    ) {
        try
        {
            m_client = m_remote.Connect();
            (this.nativeHandles, m_owner) = MacOSArm64EditorMetalLayer.Create();
            m_remote.Set(m_client, "setLayer:", nativeHandles.windowHandle);
            m_remote.Publish(sessionID, generation, m_client);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override PlatformNativeHandles nativeHandles { get; }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        RequestClose();
        // BGFX shutdown has drained its Metal command queue before the Entry releases this surface.
        m_remote.Get(m_client, "invalidate");
        m_remote.Get(m_client, "release");
        m_owner?.Dispose();
        m_remote.Dispose();
    }

    /// <inheritdoc/>
    protected override void Resize(
        int width,
        int height
    ) {
        if (m_submitted is not null)
        {
            DrainDrawable(m_submitted);
            m_submitted = null;
        }
        m_remote.Frame(nativeHandles.windowHandle, 0, 0, width, height);
        m_remote.Get(m_remote.Class("CATransaction"), "flush");
        m_first = true;
    }

    internal void Complete(BgfxDevice device)
    {
        if (m_first)
        {
            DrainDrawable(device);
            m_first = false;
        }
        else
        {
            m_submitted = device;
        }
        m_remote.Get(m_remote.Class("CATransaction"), "flush");
    }

    private void DrainDrawable(BgfxDevice device)
    {
        // The selected single-threaded Metal renderer flips on the next submission.
        // CommandQueueMtl.consume waits for a semaphore posted by the GPU completion handler.
        // Cycling all permits ensures that the older drawable has returned its permit.
        const int METAL_QUEUE_CAPACITY = 3;
        for (int index = 0; index < METAL_QUEUE_CAPACITY; index++)
        {
            device.BeginFrame();
            device.EndFrame();
        }
    }
}
