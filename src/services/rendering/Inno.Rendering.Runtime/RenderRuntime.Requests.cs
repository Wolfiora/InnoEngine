using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Runtime.Contracts;

namespace Inno.Rendering.Runtime;

public sealed partial class RenderRuntime
{
    /// <summary>
    /// Submits validated work to the active backend for ordered processing.
    /// </summary>
    /// <param name="request">
    /// The validated immutable request that defines this operation.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The bounded frame queue has reached capacity, retirement has started, or generation cleanup has faulted
    /// the owner. The request was not accepted.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The rendering owner has retired.
    /// </exception>
    public void Submit(RenderRequest request) => Submit(request, replaceQueued: false);

    /// <summary>
    /// Submits a request, optionally coalescing repeated updates of the same output before recording.
    /// </summary>
    /// <param name="request">
    /// The immutable request to record.
    /// </param>
    /// <param name="replaceQueued">
    /// Replace the last request with the same target and name in this frame's open queue.
    /// Use only for complete output replacements, such as a viewport resized before presentation.
    /// </param>
    /// <param name="outputID">
    /// Optional stable output view identity; registered <see cref="IRenderOverlaySource"/> submissions for this
    /// identity are composed over the request's world color before presentation.
    /// </param>
    public void Submit(
        RenderRequest request,
        bool replaceQueued,
        string? outputID = null
    ) {
        ArgumentNullException.ThrowIfNull(request);
        if (outputID is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputID);
            request = request.ForOutput(outputID);
        }
        lock (m_requestLock)
        {
            EnsureActive();
            List<RenderRequest> queue = m_acceptingCurrentFrame ? m_currentRequests : m_pendingRequests;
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
            EnsureRequestCapacity(1);
            queue.Add(request);
        }
    }

    /// <summary>
    /// Submits one or more independently rendered model layers for premultiplied-alpha output composition.
    /// </summary>
    /// <param name="name">
    /// Stable frame-local composition identity.
    /// </param>
    /// <param name="target">
    /// Final host-owned output target.
    /// </param>
    /// <param name="viewport">
    /// Output viewport in physical pixels.
    /// </param>
    /// <param name="format">
    /// Shared sampled color format required by every layer.
    /// </param>
    /// <param name="layers">
    /// Ordered requests, one per rendering model.
    /// </param>
    /// <param name="priority">
    /// Ascending scheduling priority relative to ordinary requests.
    /// </param>
    /// <param name="outputID">
    /// Optional stable output view identity; registered <see cref="IRenderOverlaySource"/> submissions for this
    /// identity are composed after every model layer and before presentation.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The layer set, format or output identity is invalid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The bounded frame queue is full or retirement has started.
    /// </exception>
    public void SubmitComposition(
        string name,
        RenderTarget target,
        RenderViewport viewport,
        RenderTextureFormat format,
        IReadOnlyList<RenderRequest> layers,
        int priority = 0,
        string? outputID = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(layers);
        if (outputID is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(outputID);
        }
        if (layers.Count == 0 || layers.Any(static layer => layer is null))
        {
            throw new ArgumentException("A composition requires at least one non-null model layer.", nameof(layers));
        }
        if (layers.Any(layer => layer.viewport != viewport || layer.target != target))
        {
            throw new ArgumentException("All composition layers must name the same final target and viewport.", nameof(layers));
        }
        if (!m_device.capabilities.SupportsRenderTarget(format)
            || !m_device.capabilities.SupportsSampled(format)
        ) {
            throw new ArgumentException($"The device cannot sample and render model layers in '{format}'.", nameof(format));
        }
        var composition = new CompositionRequest(name, target, viewport, format, layers.ToArray(), priority, outputID);
        lock (m_requestLock)
        {
            EnsureActive();
            EnsureRequestCapacity(1);
            (m_acceptingCurrentFrame ? m_currentCompositions : m_pendingCompositions).Add(composition);
        }
    }

    private void EnsureRequestCapacity(int additional)
    {
        int queuedCount = m_currentRequests.Count + m_pendingRequests.Count
                          + m_currentCompositions.Count + m_pendingCompositions.Count;
        if (additional > MAX_QUEUED_REQUESTS - queuedCount)
        {
            throw new InvalidOperationException("The rendering request queue is at capacity.");
        }
    }

    private void CommitProviderRequests(List<RenderRequest> requests)
    {
        lock (m_requestLock)
        {
            EnsureActive();
            if (!m_acceptingCurrentFrame)
            {
                throw new InvalidOperationException("The rendering frame no longer accepts provider requests.");
            }
            EnsureRequestCapacity(requests.Count);
            m_currentRequests.AddRange(requests);
        }
    }

    private bool TryBuildRequest(
        RenderGraphBuilder graph,
        RenderRequest request,
        int requestIndex,
        bool preservePresentationTarget,
        RenderTextureHandle outputOverride = default
    ) {
        if (request.target.kind == RenderTargetKind.Backbuffer && !outputOverride.isValid && !m_primaryPresentationSize.HasValue)
        {
            return false;
        }
        RenderPipelineAsset? asset = request.pipeline ?? m_graphicsSettings.defaultPipeline;
        if (asset is null)
        {
            PublishFrameIssue(
                new Diagnostic(
                    "RENDER_PIPELINE_UNAVAILABLE",
                    $"Render request '{request.name}' has no pipeline. The frame and UI remain active.",
                    DiagnosticSeverity.Warning,
                    request.name
                )
            );
            return false;
        }

        if (!TryGetGeneration(asset, out RenderPipelineGeneration? generation))
        {
            return false;
        }

        try
        {
            using RenderGraphMutationScope mutation = graph.BeginMutationScope();
            using RenderGraphNameScope names = graph.BeginNameScope($"Request[{requestIndex}] {request.name}");
            RenderTextureHandle outputTexture = outputOverride.isValid
                                                ? outputOverride
                                                : request.target.kind == RenderTargetKind.Texture
                                                  ? targets.Import(
                                                      graph,
                                                      request.target.texture
                                                      ?? throw new InvalidOperationException("A texture target requires a RenderTexture.")
                                                  )
                                                  : default;
            if (outputTexture.isValid && !outputOverride.isValid)
            {
                graph.MarkOutput(outputTexture);
            }

            var context = new RenderPipelineContext(
                request,
                asset,
                graph,
                m_device.capabilities,
                new RenderResourceMap(),
                m_diagnostics,
                m_resourceService,
                m_uploads,
                m_frameIndex,
                preservePresentationTarget,
                outputTexture
            );
            generation!.pipeline.Build(context);
            AddFeatures(generation.features, context);
            RenderGraphValidationResult validation = graph.Validate();
            if (!validation.isValid)
            {
                PublishGraphDiagnostics(validation.diagnostics, request.name);
                return false;
            }
            mutation.Commit();
            return true;
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            PublishFrameIssue(
                new Diagnostic(
                    "RENDER_REQUEST_FAILED",
                    $"Render request '{request.name}' was isolated after failure: {exception}",
                    DiagnosticSeverity.Error,
                    request.name
                )
            );
            return false;
        }
    }

    private void EnsureRequestProviders() => m_requestProviders = m_extensions.extensions.providers;

    private sealed record CompositionRequest(
        string name,
        RenderTarget target,
        RenderViewport viewport,
        RenderTextureFormat format,
        RenderRequest[] layers,
        int priority,
        string? outputID
    );

    private readonly record struct ScheduledWork(
        int order,
        int priority,
        string name,
        RenderRequest? request,
        CompositionRequest? composition
    );

    private sealed class ProviderRequestSink : IRenderRequestSink, IDisposable
    {
        private readonly int m_ownerThreadID = Environment.CurrentManagedThreadId;
        private readonly List<RenderRequest> m_requests = [];
        private bool m_closed;

        void IRenderRequestSink.Submit(RenderRequest request)
        {
            if (Environment.CurrentManagedThreadId != m_ownerThreadID || m_closed)
            {
                throw new InvalidOperationException("The request sink is borrowed for the provider callback only.");
            }
            ArgumentNullException.ThrowIfNull(request);
            if (m_requests.Count >= MAX_QUEUED_REQUESTS)
            {
                throw new InvalidOperationException("The rendering request queue is at capacity.");
            }
            m_requests.Add(request);
        }

        void IDisposable.Dispose()
        {
            m_closed = true;
            m_requests.Clear();
        }

        internal void Commit(RenderRuntime owner) => owner.CommitProviderRequests(m_requests);
    }
}
