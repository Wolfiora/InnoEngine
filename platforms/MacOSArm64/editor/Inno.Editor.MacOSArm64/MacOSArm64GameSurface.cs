using System;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64GameSurface : AvaloniaGameSurface
{
    private readonly MacOSArm64RemoteLayer m_remote = new();
    private nint m_layer;
    private MacOSArm64RemoteLayer.Image? m_current;
    private MacOSArm64RemoteLayer.Image? m_candidate;

    internal MacOSArm64GameSurface()
    {
        try
        {
            m_remote.Register();
            m_layer = m_remote.Get(m_remote.Get(m_remote.Class("CALayer"), "layer"), "retain");
            m_remote.Raise(m_layer);
        }
        catch
        {
            m_remote.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override void Present(
        Window window,
        PresentationViewportAttachment attachment
    ) {
        nint host = window.TryGetPlatformHandle()?.Handle ?? 0;
        nint view = m_remote.Get(host, "contentView");
        nint parent = m_remote.Get(view, "layer");
        if (parent == 0)
        {
            throw new InvalidOperationException("The Game viewport requires a layer-backed AppKit content view.");
        }
        (Guid sessionID, long generation) identity = (attachment.sessionID, attachment.generation);
        Receive(identity);
        if (m_current?.identity != identity)
        {
            throw new InvalidOperationException("The worker has no completed layer for this generation.");
        }
        nint transaction = m_remote.Class("CATransaction");
        m_remote.Get(transaction, "begin");
        try
        {
            m_remote.Set(transaction, "setDisableActions:", 1);
            bool flipped = m_remote.Get(parent, "isGeometryFlipped") != 0;
            double y = flipped ? attachment.origin.Y : window.ClientSize.Height - attachment.origin.Y - attachment.size.Y;
            // AppKit can rebuild or reorder its backing layers during a resize or move.
            // Reattach on logical layout changes, and stay anchored to the top edge
            // during live resize even when the viewport's own bounds are unchanged.
            const int FLEXIBLE_MIN_Y_MARGIN = 1 << 3;
            const int FLEXIBLE_MAX_Y_MARGIN = 1 << 5;
            m_remote.Get(m_layer, "removeFromSuperlayer");
            m_remote.Set(m_layer, "setAutoresizingMask:", flipped ? FLEXIBLE_MAX_Y_MARGIN : FLEXIBLE_MIN_Y_MARGIN);
            m_remote.Frame(m_layer, attachment.origin.X, y, attachment.size.X, attachment.size.Y);
            m_remote.Set(parent, "addSublayer:", m_layer);
        }
        finally
        {
            m_remote.Get(transaction, "commit");
            m_remote.Get(transaction, "flush");
        }
    }

    /// <inheritdoc/>
    public override void Refresh()
    {
        // Drain even before a receipt arrives. Otherwise a full queue could
        // prevent the worker from publishing the first acknowledged frame.
        Receive(m_current?.identity ?? default);
    }

    /// <inheritdoc/>
    public override void Hide() => m_remote.Get(m_layer, "removeFromSuperlayer");

    /// <inheritdoc/>
    public override void Detach()
    {
        Hide();
        m_remote.Set(m_layer, "setContents:", 0);
        m_remote.Get(m_remote.Class("CATransaction"), "flush");
        m_current?.Dispose();
        m_current = null;
        m_candidate?.Dispose();
        m_candidate = null;
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (m_layer != 0)
        {
            Detach();
            m_remote.Get(m_layer, "release");
            m_layer = 0;
            m_remote.Dispose();
        }
    }

    private void Receive((Guid sessionID, long generation) wanted)
    {
        MacOSArm64RemoteLayer.Image? next = null;
        if (m_candidate?.identity == wanted)
        {
            next = m_candidate;
            m_candidate = null;
        }
        try
        {
            // Drain at most the default Mach queue depth, even if a worker is faster than the UI.
            for (int index = 0; index < 5 && m_remote.Receive() is { } image; index++)
            {
                if (image.identity == wanted)
                {
                    next?.Dispose();
                    next = image;
                }
                else if (wanted == default || image.identity.sessionID != wanted.sessionID
                         || image.identity.generation > wanted.generation
                ) {
                    m_candidate?.Dispose();
                    m_candidate = image;
                }
                else
                {
                    image.Dispose();
                }
            }
            if (next is null)
            {
                return;
            }
            nint transaction = m_remote.Class("CATransaction");
            m_remote.Get(transaction, "begin");
            m_remote.Set(transaction, "setDisableActions:", 1);
            m_remote.Set(m_layer, "setContents:", next.contents);
            m_remote.Get(transaction, "commit");
            m_remote.Get(transaction, "flush");
            m_current?.Dispose();
            m_current = next;
            next = null;
        }
        finally
        {
            next?.Dispose();
        }
    }
}
