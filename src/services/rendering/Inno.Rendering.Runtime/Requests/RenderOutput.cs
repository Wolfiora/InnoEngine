using System;
using System.Collections.Generic;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Shares a presentation destination across sessions. A renderer can be replaced between
/// frames without retaining requests from the previous device.
/// </summary>
public sealed class RenderOutput
{
    private readonly List<RenderBackend> m_pending = [];
    private Renderer? m_renderer;

    internal bool isConnected => m_renderer is not null;

    internal void Connect(Renderer target)
    {
        if (m_renderer is not null)
        {
            throw new InvalidOperationException("This output already has a renderer.");
        }
        m_renderer = target;
    }

    internal void Disconnect(Renderer target)
    {
        if (!ReferenceEquals(m_renderer, target)) return;
        DiscardAll();
        m_renderer = null;
    }

    internal void Enqueue(RenderBackend source) => m_pending.Add(source);

    internal void Remove(RenderBackend source)
    {
        m_pending.Remove(source);
        source.Discard();
    }

    internal void Flush(RenderBackend? source)
    {
        if (source is not null)
        {
            if (!m_pending.Remove(source)) return;
            try
            {
                source.Flush(m_renderer!);
            }
            finally
            {
                source.Discard();
            }
            return;
        }
        try
        {
            foreach (RenderBackend pending in m_pending)
            {
                pending.Flush(m_renderer!);
            }
        }
        finally
        {
            DiscardAll();
        }
    }

    internal void DiscardAll()
    {
        foreach (RenderBackend pending in m_pending)
        {
            pending.Discard();
        }
        m_pending.Clear();
    }
}
