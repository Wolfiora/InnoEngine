using System;
using System.Collections.Generic;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Holds the published requests of one session. Pass the module's buffer to
/// <see cref="Renderer.RenderFrame"/> to present that session independently.
/// </summary>
public sealed class RenderRequestBuffer
{
    private readonly List<RenderRequest> m_pending = [];

    internal RenderRequestBuffer() {}

    internal bool isEmpty => m_pending.Count == 0;

    internal void Append(List<RenderRequest> requests)
    {
        if (requests.Count > RenderRequestQueue.CAPACITY - m_pending.Count)
        {
            throw new InvalidOperationException("The session presentation queue is at capacity.");
        }
        m_pending.AddRange(requests);
    }

    internal void Flush(IRenderRequestSink target)
    {
        foreach (RenderRequest request in m_pending)
        {
            target.Submit(request);
        }
    }

    internal void Clear() => m_pending.Clear();
}
