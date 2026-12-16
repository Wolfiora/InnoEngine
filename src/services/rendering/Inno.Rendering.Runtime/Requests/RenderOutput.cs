using System;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Routes session requests to the current renderer. A session without a display retains no requests.
/// </summary>
public sealed class RenderOutput : IRenderRequestSink
{
    private Renderer? m_renderer;

    /// <inheritdoc/>
    public void Submit(RenderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        m_renderer?.Submit(request);
    }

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
        if (ReferenceEquals(m_renderer, target)) m_renderer = null;
    }
}
