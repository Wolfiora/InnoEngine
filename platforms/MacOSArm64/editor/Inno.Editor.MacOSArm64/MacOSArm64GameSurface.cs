using System;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64GameSurface : AvaloniaGameSurface
{
    private readonly MacOSArm64RemoteLayer m_remote = new();
    private nint m_layer;
    private (Guid sessionID, long generation) m_identity;

    internal MacOSArm64GameSurface()
    {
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
        nint next = identity == m_identity ? m_layer : m_remote.Resolve(identity.sessionID, identity.generation);
        nint transaction = m_remote.Class("CATransaction");
        m_remote.Get(transaction, "begin");
        try
        {
            m_remote.Set(transaction, "setDisableActions:", 1);
            double y = m_remote.Get(parent, "isGeometryFlipped") != 0
                       ? attachment.origin.Y
                       : window.ClientSize.Height - attachment.origin.Y - attachment.size.Y;
            m_remote.Scale(next, 1 / attachment.scale);
            m_remote.Frame(next, attachment.origin.X, y, attachment.size.X, attachment.size.Y);
            if (m_remote.Get(next, "superlayer") != parent)
            {
                m_remote.Set(parent, "addSublayer:", next);
            }
            if (next != m_layer)
            {
                Detach();
                m_layer = next;
                m_identity = identity;
            }
        }
        finally
        {
            m_remote.Get(transaction, "commit");
        }
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        if (m_layer != 0)
        {
            m_remote.Get(m_layer, "removeFromSuperlayer");
            m_remote.Get(m_layer, "release");
            m_layer = 0;
            m_identity = default;
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        Detach();
        m_remote.Dispose();
    }
}
