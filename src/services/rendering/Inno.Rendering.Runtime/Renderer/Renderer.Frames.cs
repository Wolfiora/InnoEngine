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

namespace Inno.Rendering.Runtime;

public sealed partial class Renderer
{
    /// <summary>
    /// Collects requests and submits a single device frame on the application thread.
    /// </summary>
    /// <param name="deltaTime">
    /// Elapsed time in seconds for model and request providers.
    /// </param>
    /// <param name="submit">
    /// Optional presentation work performed after opening the frame and before collecting requests.
    /// </param>
    /// <param name="source">
    /// Present only this session when multiple worlds are rendered independently. Omit to
    /// collect all sessions contributing to a single application frame.
    /// </param>
    public void RenderFrame(
        float deltaTime,
        Action? submit = null,
        RenderRequestBuffer? source = null
    ) {
        EnsureActive();
        if (m_frameOpen) throw new InvalidOperationException("The renderer already has an open frame.");
        using IDisposable graphics = EnterExecutionScope();
        try
        {
            m_output?.Flush(source);
            BeginRendering();
        }
        catch
        {
            lock (m_requests)
            {
                m_requests.pendingRequests.Clear();
                m_requests.pendingCompositions.Clear();
            }
            throw;
        }
        try
        {
            submit?.Invoke();
            CollectRendering(deltaTime);
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            try
            {
                CompleteRendering();
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Frame preparation and submission failed.", failure, cleanup);
            }
            throw;
        }
        CompleteRendering();
    }

    private void BeginRendering()
    {
        PruneRetiredGenerations();
        EnsureRequestProviders();
        m_currentFrameIssues.Clear();
        m_device.BeginFrame();
        m_frameOpen = true;
        lock (m_contributorLock)
        {
            m_frameContributors = m_contributorSnapshot;
        }
        try
        {
            m_resourceService.BeginFrame(m_frameIndex);
            m_uploads.BeginFrame(m_frameIndex);
            targets.PrepareFrame();
            m_primaryPresentationSize = m_device.primaryPresentationSize;
            if (m_primaryPresentationSize is RenderPresentationSize size && !size.isValid)
            {
                throw new InvalidOperationException("The render device reported an invalid primary presentation extent.");
            }
            m_primaryPresentationViewport = m_primaryPresentationSize is RenderPresentationSize available
                                            ? ResolvePrimaryPresentationViewport(available)
                                            : null;
            lock (m_requests)
            {
                m_requests.currentRequests.Clear();
                m_requests.currentRequests.AddRange(m_requests.pendingRequests);
                m_requests.pendingRequests.Clear();
                m_requests.currentCompositions.Clear();
                m_requests.currentCompositions.AddRange(m_requests.pendingCompositions);
                m_requests.pendingCompositions.Clear();
                m_requests.acceptingCurrentFrame = true;
            }
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            m_frameContributors = RenderContributorSnapshot.EMPTY;
            m_scratch.Clear();
            throw;
        }
        catch
        {
            try
            {
                _ = m_device.EndFrame();
            }
            finally
            {
                m_resourceService.EndMutation();
                m_frameOpen = false;
                m_frameContributors = RenderContributorSnapshot.EMPTY;
                m_scratch.Clear();
            }
            throw;
        }
    }

    /// <summary>
    /// Submits render work for the current frame.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    private void CollectRendering(float deltaTime)
    {
        if (!m_frameOpen || m_requestProviders is null)
        {
            return;
        }

        using ContentReadScope content = GetFrameContentScope();
        InputSnapshot input = m_inputSnapshotProvider?.Invoke() ?? InputSnapshot.empty;
        RenderOutputInput outputInput = CreatePrimaryOutputInput(input);
        var context = new RenderRequestProviderContext(
            this,
            content,
            m_device.capabilities,
            m_primaryPresentationSize,
            m_primaryPresentationViewport,
            m_frameIndex,
            deltaTime,
            this,
            outputInput
        );
        if (m_primaryModelOutputEnabled)
        {
            CollectModelOutput(content, input, outputInput, deltaTime);
        }
        foreach (RenderExtensionRegistry.RequestProviderEntry entry in m_requestProviders.providers)
        {
            try
            {
                entry.provider.Submit(context);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                PublishFrameIssue(
                    new Diagnostic(
                        "RENDER_REQUEST_PROVIDER_FAILED",
                        $"Render request provider '{entry.id}' was isolated after failure: {exception}",
                        DiagnosticSeverity.Error,
                        entry.id
                    )
                );
            }
        }
    }

    private ContentReadScope GetFrameContentScope()
    {
        if (m_contentScopeProvider is null)
        {
            return ContentReadScope.empty;
        }
        try
        {
            return m_contentScopeProvider()
                   ?? throw new InvalidOperationException("The host content-scope provider returned null.");
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            PublishFrameIssue(
                new Diagnostic(
                    "RENDER_CONTENT_SCOPE_FAILED",
                    $"The host content scope failed and an empty scope was used for this frame: {exception}",
                    DiagnosticSeverity.Error,
                    "Renderer"
                )
            );
            return ContentReadScope.empty;
        }
    }

    /// <summary>
    /// Completes the current render frame and releases frame-scoped state.
    /// </summary>
    private void CompleteRendering()
    {
        if (!m_frameOpen)
        {
            return;
        }

        int executedViewCount = 0;
        int culledPassCount = 0;
        int graphCompileCount = 0;
        bool retirementPending = false;
        RenderGraphCompileResult? recordedOutput = null;
        try
        {
            lock (m_requests)
            {
                m_requests.acceptingCurrentFrame = false;
            }

            RenderGraphBuilder graph = CreateGraph();
            AddPrimaryPresentationBackground(graph);
            PrepareContributors();
            CompleteViewContentFrame();
            int requestIndex = 0;
            RenderPresentationComposer presentation = m_scratch.presentation;
            foreach (RenderRequest request in m_requests.currentRequests)
            {
                m_scratch.scheduled.Add(new ScheduledWork(m_scratch.scheduled.Count, request.priority, request.name, request, null));
            }
            foreach (CompositionRequest composition in m_requests.currentCompositions)
            {
                m_scratch.scheduled.Add(
                    new ScheduledWork(m_scratch.scheduled.Count, composition.priority, composition.name, null, composition)
                );
            }
            m_scratch.scheduled.Sort(static (
                left,
                right
            ) =>
            {
                int priority = left.priority.CompareTo(right.priority);
                if (priority != 0)
                {
                    return priority;
                }
                int name = StringComparer.Ordinal.Compare(left.name, right.name);
                return name != 0 ? name : left.order.CompareTo(right.order);
            });
            foreach (ScheduledWork work in m_scratch.scheduled)
            {
                m_resourceService.BeginOutput();
                RenderTarget target;
                bool built;
                if (work.composition is CompositionRequest composition)
                {
                    target = composition.target;
                    built = BuildComposition(graph, composition, ref requestIndex);
                }
                else
                {
                    RenderRequest request = work.request!;
                    target = request.target;
                    bool preservePresentationTarget = presentation.MustPreserve(request);
                    built = TryBuildRequest(graph, request, requestIndex++, preservePresentationTarget);
                    if (built)
                    {
                        presentation.Commit(request);
                    }
                }
                if (target.texture is RenderTexture output)
                {
                    RenderTargetArtifactStatus status = m_resourceService.outputDependencies;
                    if (!built && status == RenderTargetArtifactStatus.Ready)
                    {
                        status = RenderTargetArtifactStatus.Failed;
                    }
                    m_scratch.outputDependencies[output] = RenderResourceService.CombineOutputDependencies(
                        m_scratch.outputDependencies.GetValueOrDefault(output),
                        status
                    );
                }
            }

            AddContributors(graph, m_scratch.contributors);
            graphCompileCount++;
            RenderGraphCompileResult result = CompileFrameGraph(graph);
            culledPassCount = result.culledPassCount;
            PublishGraphDiagnostics(result.diagnostics, "Frame");
            if (result.graph is not null)
            {
                executedViewCount = result.graph.passes.Count;
                if (executedViewCount != 0)
                {
                    m_resourceService.EndMutation();
                    m_device.Execute(result.graph, m_frameIndex);
                    m_resourceService.BeginMutation();
                }
            }
            recordedOutput = result;
            m_resourceService.SweepUnused();
            m_uploads.SweepUnused();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            retirementPending = true;
            throw;
        }
        finally
        {
            try
            {
                if (!retirementPending)
                {
                    EndRenderingFrame(executedViewCount, culledPassCount, graphCompileCount, recordedOutput);
                }
            }
            finally
            {
                m_scratch.Clear();
                m_frameContributors = RenderContributorSnapshot.EMPTY;
            }
        }
    }

    private void EndRenderingFrame(
        int executedViewCount,
        int culledPassCount,
        int graphCompileCount,
        RenderGraphCompileResult? recordedOutput
    ) {
        RenderDeviceFrameCounters counters = m_device.frameCounters;
        RenderDeviceAllocationCounters? allocations = m_device.allocationCounters;
        m_resourceService.EndMutation();
        try
        {
            _ = m_device.EndFrame();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            m_deviceFrameEndFailed = true;
            throw;
        }
        catch
        {
            CompleteFrameState(deviceFrameEndFailed: true);
            throw;
        }
        try
        {
            if (recordedOutput is { } output)
            {
                targets.MarkWrittenOutputs(output.graph, m_scratch.outputDependencies, m_frameIndex);
            }
        }
        finally
        {
            CompleteFrameState();
        }

        void CompleteFrameState(bool deviceFrameEndFailed = false)
        {
            m_frameOpen = deviceFrameEndFailed;
            m_deviceFrameEndFailed = deviceFrameEndFailed;
            ReconcileFrameIssues();
            m_uploads.EndFrame();
            m_requests.currentRequests.Clear();
            m_requests.currentCompositions.Clear();
            m_frameIndex++;
            m_graphicsSettings.frameStatistics = new RenderFrameStatistics(
                m_frameIndex,
                executedViewCount,
                counters.drawCount,
                counters.dispatchCount,
                culledPassCount,
                allocations,
                graphCompileCount
            );
        }
    }

    private void CompleteViewContentFrame()
    {
        foreach (RenderExtensionRegistry.ContentSourceEntry entry in m_extensions.extensions.sources.sources)
        {
            if (entry.source is not IViewContentFrameSource source)
            {
                continue;
            }
            try
            {
                source.CompleteFrame(m_frameIndex);
            }
            catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
            {
                throw;
            }
            catch (Exception exception)
            {
                PublishFrameIssue(
                    new Diagnostic(
                        "RENDER_VIEW_CONTENT_FRAME_FAILED",
                        $"View content source '{entry.id}' failed to complete its frame: {exception}",
                        DiagnosticSeverity.Error,
                        entry.id
                    )
                );
            }
        }
    }

    private RenderGraphBuilder CreateGraph()
    {
        m_graphGeneration++;
        if (m_graphGeneration == 0)
        {
            m_graphGeneration++;
        }
        return new RenderGraphBuilder(m_graphGeneration, m_device.capabilities);
    }

    private sealed class ViewContentSink : IViewContentSink
    {
        private readonly List<ViewContentItem> m_items = [];

        /// <summary>
        /// Submits validated work to the active backend for ordered processing.
        /// </summary>
        /// <param name="item">
        /// The stored item associated with the validated handle.
        /// </param>
        public void Submit(ViewContentItem item)
        {
            ArgumentNullException.ThrowIfNull(item);
            m_items.Add(item);
        }

        internal IReadOnlyList<ViewContentItem> items => m_items;
    }
}
