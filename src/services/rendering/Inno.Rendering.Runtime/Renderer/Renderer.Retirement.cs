using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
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
    private bool m_resourceServiceNeedsFrameProgress;
    private bool m_retirementFrameOpen;
    private bool m_deviceFrameEndFailed;

    /// <summary>
    /// Advances one owner-thread device frame to retire canceled readbacks during shutdown.
    /// </summary>
    /// <remarks>
    /// This advances render-resource retirement only; it does not run render contributors or runtime updates.
    /// Call between frames while the runtime is active and before disposing its owners.
    /// </remarks>
    public void DrainPendingReadbacksForShutdown()
    {
        EnsureActive();
        if (m_frameOpen && !m_retirementFrameOpen)
        {
            if (!m_deviceFrameEndFailed)
            {
                throw new InvalidOperationException("Readback retirement can only be drained between render frames.");
            }
            _ = m_device.EndFrame();
            m_frameOpen = false;
            m_deviceFrameEndFailed = false;
        }
        Exception? failure = null;
        if (!m_retirementFrameOpen)
        {
            try
            {
                m_device.BeginFrame();
                m_frameOpen = true;
                m_retirementFrameOpen = true;
                try
                {
                    m_resourceService.BeginFrame(m_frameIndex);
                }
                finally
                {
                    m_resourceService.EndMutation();
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }
        if (m_retirementFrameOpen)
        {
            try
            {
                _ = m_device.EndFrame();
                m_frameOpen = false;
                m_retirementFrameOpen = false;
                m_deviceFrameEndFailed = false;
                m_frameIndex++;
            }
            catch (Exception endFrameFailure)
            {
                failure = failure is null ? endFrameFailure : new AggregateException(failure, endFrameFailure);
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    /// <summary>
    /// Detaches this feature and releases generation-scoped state.
    /// </summary>
    private void ReleaseRendering()
    {
        if (m_disposed)
        {
            return;
        }
        if (m_extensions is null)
        {
            m_contributors.Clear();
            m_disposed = true;
            return;
        }
        if (m_retirement is null)
        {
            lock (m_requests)
            {
                m_retirement = new RenderRetirementQueue();
                m_graphCapture?.TrySetCanceled();
                m_graphCapture = null;
            }
            m_retirement.Add(() => m_reloadSession?.Rollback());
            m_retirement.Add(RetireGenerations);
            m_retirement.Add(m_extensions.Dispose);
            m_retirement.Add(() =>
            {
                m_graphicsSettings?.Retire();
                m_requestProviders = null;
                lock (m_requests)
                {
                    m_requests.acceptingCurrentFrame = false;
                    m_requests.pendingRequests.Clear();
                    m_requests.currentRequests.Clear();
                    m_requests.pendingCompositions.Clear();
                    m_requests.currentCompositions.Clear();
                }
                lock (m_contributorLock)
                {
                    m_contributors.Clear();
                    m_contributorSnapshot = RenderContributorSnapshot.EMPTY;
                    m_frameContributors = RenderContributorSnapshot.EMPTY;
                    m_overlaySources.Clear();
                    m_overlaySnapshot = [];
                    m_frameOverlaySources = [];
                }
                m_overlayVersions.Clear();
                m_scratch.Clear();
            });
            m_retirement.Add(() =>
            {
                if (!m_frameOpen && m_resourceService is not null)
                {
                    m_device.BeginFrame();
                    m_frameOpen = true;
                }
            });
            if (targets is not null) m_retirement.Add(targets.Dispose);
            if (m_compositor is not null) m_retirement.Add(m_compositor.Dispose);
            if (m_uploads is not null) m_retirement.Add(m_uploads.Dispose);
            if (m_resourceService is not null) m_retirement.Add(DisposeResourcesDuringRetirement);
            m_retirement.Add(() =>
            {
                if (m_frameOpen)
                {
                    _ = m_device.EndFrame();
                    m_retirementFrameOpen = false;
                    m_deviceFrameEndFailed = false;
                    m_frameIndex++;
                }
                m_frameOpen = false;
            });
            if (m_uploads is not null) m_retirement.Add(m_uploads.EndFrame);
        }
        try
        {
            m_extensions.Retire(m_retirement);
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch
        {
            m_disposed = true;
            throw;
        }
        m_disposed = true;
    }

    private void DisposeResourcesDuringRetirement()
    {
        if (m_resourceServiceNeedsFrameProgress)
        {
            AdvanceRetirementDeviceFrame();
        }
        try
        {
            m_resourceService.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            m_resourceServiceNeedsFrameProgress = true;
            try
            {
                AdvanceRetirementDeviceFrame();
            }
            catch (Exception frameProgressFailure)
            {
                throw new RetirementPendingException(
                    "Rendering resources remain pending after a failed retirement-frame advance.",
                    new AggregateException(pendingRetirement, frameProgressFailure)
                );
            }
            throw;
        }
    }

    private void AdvanceRetirementDeviceFrame()
    {
        try
        {
            if (m_frameOpen)
            {
                _ = m_device.EndFrame();
                m_frameOpen = false;
                m_retirementFrameOpen = false;
                m_deviceFrameEndFailed = false;
                m_frameIndex++;
            }
            m_device.BeginFrame();
            m_frameOpen = true;
            m_resourceServiceNeedsFrameProgress = false;
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            throw new RetirementPendingException(
                "Rendering resources remain pending while the owner advances a retirement frame.",
                failure
            );
        }
    }

    private void RetireGenerations()
    {
        var resources = new RenderRetirementQueue();
        foreach (GenerationCacheEntry entry in m_generations.Values)
        {
            if (entry.lastGood is not null)
            {
                resources.Add(entry.lastGood.Dispose);
            }
        }
        try
        {
            m_extensions.Retire(resources);
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch
        {
            m_generations.Clear();
            throw;
        }
        m_generations.Clear();
    }

    private void PruneRetiredAssets()
    {
        try
        {
            foreach ((RenderPipelineAsset asset, GenerationCacheEntry entry) in m_generations)
            {
                if (entry.hasAssetOwner && !ReferenceEquals(entry.assetIdentity.Resolve<RenderPipelineAsset>(), asset))
                {
                    m_retiredAssets.Add(asset);
                }
            }
            foreach (RenderPipelineAsset asset in m_retiredAssets)
            {
                GenerationCacheEntry entry = m_generations[asset];
                m_extensions.Retire(entry.lastGood);
                m_diagnostics.Resolve("RENDER_EXTENSION_GENERATION_FAILED", objectID: entry.assetIdentity.persistentID);
                m_generations.Remove(asset);
            }
        }
        finally
        {
            m_retiredAssets.Clear();
        }
    }
}
