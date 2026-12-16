using System;
using System.Collections.Generic;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Holds one session's published requests until its presentation frame. Supply a distinct
/// instance to each session, including sessions that share a renderer.
/// </summary>
public sealed class RenderBackend
{
    private readonly List<RenderRequest> m_pending = [];
    private RenderOutput? m_output;

    internal void Connect(RenderOutput output)
    {
        if (m_output is not null)
        {
            throw new InvalidOperationException("The render backend already belongs to a session.");
        }
        m_output = output;
    }

    internal void Publish(List<RenderRequest> requests)
    {
        if (requests.Count == 0 || !m_output!.isConnected) return;
        if (requests.Count > RenderRequestQueue.CAPACITY - m_pending.Count)
        {
            throw new InvalidOperationException("The session presentation queue is at capacity.");
        }
        if (m_pending.Count == 0) m_output.Enqueue(this);
        m_pending.AddRange(requests);
    }

    internal void Flush(IRenderRequestSink target)
    {
        foreach (RenderRequest request in m_pending)
        {
            target.Submit(request);
        }
    }

    internal void Discard() => m_pending.Clear();

    internal void Disconnect()
    {
        m_output?.Remove(this);
        m_output = null;
    }
}
