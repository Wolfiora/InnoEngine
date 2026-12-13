using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64GameSurface : AvaloniaGameSurface
{
    private const int QUEUE_DEPTH = 5;
    private const int FLEXIBLE_MIN_Y_MARGIN = 1 << 3;
    private const int FLEXIBLE_MAX_Y_MARGIN = 1 << 5;

    private readonly MacOSArm64RemoteLayer m_remote = new();
    private readonly List<MacOSArm64RemoteLayer.Image> m_pending = new(QUEUE_DEPTH);
    private readonly nint m_transaction;
    private nint m_layer;
    private MacOSArm64RemoteLayer.Image? m_current;
    private Window? m_window;
    private PresentationViewportAttachment? m_attachment;
    private double m_hostHeight;

    internal MacOSArm64GameSurface()
    {
        try
        {
            m_remote.Register();
            m_transaction = m_remote.Class("CATransaction");
            m_layer = m_remote.Get(m_remote.Get(m_remote.Class("CALayer"), "layer"), "retain");
            if (m_layer == 0)
            {
                throw new InvalidOperationException("Could not create the Game viewport layer.");
            }
            m_remote.Raise(m_layer);
        }
        catch
        {
            m_remote.Get(m_layer, "release");
            m_remote.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override void Present(
        Window window,
        PresentationViewportAttachment attachment
    ) {
        ObjectDisposedException.ThrowIf(m_layer == 0, this);
        Receive();
        Update(window, attachment);
    }

    /// <inheritdoc/>
    public override void Refresh()
    {
        ObjectDisposedException.ThrowIf(m_layer == 0, this);
        // Drain before the first receipt too, so a busy port cannot stall a checkpoint.
        Receive();
        if (m_window is not null && m_attachment is not null)
        {
            Update(m_window, m_attachment);
        }
    }

    /// <inheritdoc/>
    public override void Hide()
    {
        if (m_window is null) return;

        RemoveLayer(clear: false);
        m_window = null;
        m_attachment = null;
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        if (m_current is not null)
        {
            RemoveLayer(clear: true);
            m_window = null;
            m_attachment = null;
            m_current.Dispose();
            m_current = null;
        }
        foreach (MacOSArm64RemoteLayer.Image image in m_pending)
        {
            image.Dispose();
        }
        m_pending.Clear();
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (m_layer == 0) return;

        Detach();
        m_remote.Get(m_layer, "release");
        m_layer = 0;
        m_remote.Dispose();
    }

    private void Receive()
    {
        // Keep only the latest image per identity. A retiring worker can still send
        // after its replacement has published the only frame of a paused generation.
        for (int index = 0; index < QUEUE_DEPTH && m_remote.Receive() is { } image; index++)
        {
            if (m_current is { } current && current.identity.sessionID == image.identity.sessionID
                && image.identity.generation < current.identity.generation
            ) {
                image.Dispose();
                continue;
            }
            int previous = FindPending(image.identity);
            if (previous >= 0 || m_pending.Count == QUEUE_DEPTH)
            {
                int discard = previous >= 0 ? previous : 0;
                m_pending[discard].Dispose();
                m_pending.RemoveAt(discard);
            }
            m_pending.Add(image);
        }
    }

    private int FindPending((Guid sessionID, long generation) identity)
    {
        for (int index = 0; index < m_pending.Count; index++)
        {
            if (m_pending[index].identity == identity) return index;
        }
        return -1;
    }

    private void Update(
        Window window,
        PresentationViewportAttachment attachment
    ) {
        (Guid sessionID, long generation) identity = (attachment.sessionID, attachment.generation);
        int pending = FindPending(identity);
        if (pending < 0 && m_current?.identity != identity)
        {
            throw new InvalidOperationException(
                $"No completed Game layer is available for generation {identity.generation}."
            );
        }

        nint host = window.TryGetPlatformHandle()?.Handle ?? 0;
        nint parent = m_remote.Get(m_remote.Get(host, "contentView"), "layer");
        if (parent == 0)
        {
            throw new InvalidOperationException("The Game viewport requires a layer-backed AppKit content view.");
        }

        // AppKit can replace the backing layer even when Avalonia coalesces the layout.
        bool reattach = m_remote.Get(m_layer, "superlayer") != parent;
        bool layout = reattach || m_attachment != attachment || m_hostHeight != window.ClientSize.Height;
        if (!layout && pending < 0 && m_remote.Get(m_layer, "contents") != 0) return;

        MacOSArm64RemoteLayer.Image next = pending >= 0 ? m_pending[pending] : m_current!;
        BeginTransaction();
        try
        {
            m_remote.Set(m_layer, "setContents:", next.contents);
            if (layout)
            {
                bool flipped = m_remote.Get(parent, "isGeometryFlipped") != 0;
                double y = flipped
                           ? attachment.origin.Y
                           : window.ClientSize.Height - attachment.origin.Y - attachment.size.Y;
                m_remote.Set(m_layer, "setAutoresizingMask:", flipped ? FLEXIBLE_MAX_Y_MARGIN : FLEXIBLE_MIN_Y_MARGIN);
                m_remote.Frame(m_layer, attachment.origin.X, y, attachment.size.X, attachment.size.Y);
            }
            if (reattach)
            {
                m_remote.Set(parent, "addSublayer:", m_layer);
            }
        }
        finally
        {
            CommitTransaction();
        }

        m_window = window;
        m_attachment = attachment;
        m_hostHeight = window.ClientSize.Height;
        if (pending < 0) return;

        m_pending.RemoveAt(pending);
        bool handoff = m_current?.identity != identity;
        m_current?.Dispose();
        m_current = next;
        if (!handoff) return;

        for (int index = m_pending.Count - 1; index >= 0; index--)
        {
            MacOSArm64RemoteLayer.Image image = m_pending[index];
            if (image.identity.sessionID == identity.sessionID && image.identity.generation < identity.generation)
            {
                image.Dispose();
                m_pending.RemoveAt(index);
            }
        }
    }

    private void RemoveLayer(bool clear)
    {
        BeginTransaction();
        try
        {
            m_remote.Get(m_layer, "removeFromSuperlayer");
            if (clear)
            {
                m_remote.Set(m_layer, "setContents:", 0);
            }
        }
        finally
        {
            CommitTransaction();
        }
    }

    private void BeginTransaction()
    {
        m_remote.Get(m_transaction, "begin");
        m_remote.Set(m_transaction, "setDisableActions:", 1);
    }

    private void CommitTransaction()
    {
        m_remote.Get(m_transaction, "commit");
        m_remote.Get(m_transaction, "flush");
    }
}
