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
    private readonly List<RenderRequest> m_frameRequests = [];
    private RenderOutput m_output = null!;
    private bool m_produced;

    /// <summary>
    /// Gets the published requests for rendering this session independently.
    /// </summary>
    public RenderRequestBuffer requests { get; } = new();

    /// <inheritdoc/>
    public void Submit(RenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!isStarted) throw new InvalidOperationException("The session cannot accept render requests.");
        if (m_frameRequests.Count >= RenderRequestQueue.CAPACITY)
        {
            throw new InvalidOperationException("The session rendering request queue is at capacity.");
        }
        m_frameRequests.Add(request);
    }

    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context) => m_output = context.services.Get<RenderOutput>();

    /// <inheritdoc/>
    protected override void OnProduceOutput(RuntimeContext context)
    {
        m_output.Publish(requests, m_frameRequests);
        m_frameRequests.Clear();
        m_produced = true;
    }

    /// <inheritdoc/>
    protected override void OnEndFrame(RuntimeContext context)
    {
        // Requests submitted after output belong to the next frame. Discard an aborted frame.
        if (!m_produced) m_frameRequests.Clear();
        m_produced = false;
    }

    /// <inheritdoc/>
    protected override void OnStop(RuntimeContext context)
    {
        m_frameRequests.Clear();
        m_output?.Remove(requests);
    }
}
