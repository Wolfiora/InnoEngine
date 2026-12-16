using System;
using System.Collections.Generic;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

internal sealed class RenderRequestQueue : IRenderRequestSink
{
    internal const int CAPACITY = 4096;

    /// <inheritdoc/>
    public void Submit(RenderRequest request) => Submit(request, false);

    internal List<RenderRequest> pendingRequests { get; } = [];
    internal List<RenderRequest> currentRequests { get; } = [];
    internal List<CompositionRequest> pendingCompositions { get; } = [];
    internal List<CompositionRequest> currentCompositions { get; } = [];
    internal bool acceptingCurrentFrame { get; set; }

    internal void Submit(
        RenderRequest request,
        bool replaceQueued
    ) {
        ArgumentNullException.ThrowIfNull(request);
        lock (this)
        {
            List<RenderRequest> queue = acceptingCurrentFrame ? currentRequests : pendingRequests;
            if (replaceQueued)
            {
                for (int index = queue.Count - 1; index >= 0; index--)
                {
                    if (queue[index].target == request.target && queue[index].name == request.name)
                    {
                        queue[index] = request;
                        return;
                    }
                }
            }
            EnsureCapacity(1);
            queue.Add(request);
        }
    }

    internal void EnsureCapacity(int additional)
    {
        int queuedCount = currentRequests.Count + pendingRequests.Count
                          + currentCompositions.Count + pendingCompositions.Count;
        if (additional > CAPACITY - queuedCount)
        {
            throw new InvalidOperationException("The rendering request queue is at capacity.");
        }
    }
}

internal sealed record CompositionRequest(
    string name,
    RenderTarget target,
    RenderViewport viewport,
    RenderTextureFormat format,
    RenderRequest[] layers,
    int priority,
    string? outputID
);
