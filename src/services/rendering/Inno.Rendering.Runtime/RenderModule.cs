using System;
using System.Collections.Generic;
using Inno.Runtime.Contracts;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Collects one session's requests and publishes them at the end of its simulation frame.
/// </summary>
[RuntimeModule("inno.runtime.render-requests", order = 1000)]
public sealed class RenderModule : RuntimeModule, IRenderRequestSink
{
    private readonly List<RenderRequest> m_requests = [];
    private RenderBackend m_backend = null!;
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
    protected override void OnStart(RuntimeContext context)
    {
        RenderOutput output = context.services.Get<RenderOutput>();
        RenderBackend backend = context.services.Get<RenderBackend>();
        backend.Connect(output);
        m_backend = backend;
    }

    /// <inheritdoc/>
    protected override void OnProduceOutput(RuntimeContext context)
    {
        m_backend.Publish(m_requests);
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
        m_backend?.Disconnect();
    }
}
