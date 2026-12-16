using System;
using System.Collections.Generic;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Shares a presentation destination across sessions. A renderer can be replaced between
/// frames without retaining requests from the previous device.
/// </summary>
public sealed class RenderOutput
{
    private readonly List<RenderRequestBuffer> m_pending = [];
    private Renderer? m_renderer;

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

    internal void Publish(
        RenderRequestBuffer source,
        List<RenderRequest> requests
    ) {
        if (m_renderer is null || requests.Count == 0) return;
        bool enqueue = source.isEmpty;
        source.Append(requests);
        if (enqueue) m_pending.Add(source);
    }

    internal void Remove(RenderRequestBuffer source)
    {
        m_pending.Remove(source);
        source.Clear();
    }

    internal void Flush(RenderRequestBuffer? source)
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
                source.Clear();
            }
            return;
        }
        try
        {
            foreach (RenderRequestBuffer pending in m_pending)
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
        foreach (RenderRequestBuffer pending in m_pending)
        {
            pending.Clear();
        }
        m_pending.Clear();
    }
}
