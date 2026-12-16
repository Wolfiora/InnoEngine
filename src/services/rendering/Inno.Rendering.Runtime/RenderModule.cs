using System;
using System.Collections.Generic;
using Inno.Runtime.Contracts;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Collects this session's requests until its output phase. A worker can acquire or release
/// a presentation device between frames without replacing the session.
/// </summary>
[RuntimeModule("inno.runtime.render-requests", order = 1000)]
public sealed class RenderModule : RuntimeModule, IRenderRequestSink
{
    private readonly List<RenderRequest> m_requests = [];
    private IRenderRequestSink? m_output;
    private bool m_produced;

    /// <inheritdoc/>
    public void Submit(RenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!isStarted) throw new InvalidOperationException("The session cannot accept render requests.");
        if (m_requests.Count >= RenderRequestQueue.CAPACITY)
        {
            throw new InvalidOperationException("The session rendering request queue is at capacity.");
        }
        m_requests.Add(request);
    }

    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context) => context.services.TryGet(out m_output);

    /// <inheritdoc/>
    protected override void OnProduceOutput(RuntimeContext context)
    {
        if (m_requests.Count != 0 && m_output is not null)
        {
            foreach (RenderRequest request in m_requests)
            {
                m_output.Submit(request);
            }
        }
        m_requests.Clear();
        m_produced = true;
    }

    /// <inheritdoc/>
    protected override void OnEndFrame(RuntimeContext context)
    {
        // Requests submitted after output belong to the next frame. Discard an aborted frame.
        if (!m_produced) m_requests.Clear();
        m_produced = false;
    }

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        m_requests.Clear();
        m_output = null;
    }
}
