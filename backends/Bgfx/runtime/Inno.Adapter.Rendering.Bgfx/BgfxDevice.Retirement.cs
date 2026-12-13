using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Adapter.Platform;
using Inno.Core.Execution;
using Inno.Native.Bgfx;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx;

public sealed unsafe partial class BgfxDevice
{
    private readonly HashSet<ulong> m_externalTextures = [];
    private readonly Queue<(ulong submission, TaskCompletionSource completion)> m_textureRetirements = [];

    /// <summary>
    /// Advances pending external texture destruction to the render-thread acknowledgment point.
    /// Call from the API thread between frames. The borrowed native resources remain caller-owned.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A frame is open or the device is unavailable for resource operations.
    /// </exception>
    public void FlushExternalTextureRetirements()
    {
        EnsureResourceSafetyPoint();
        if (m_frameOpen)
        {
            throw new InvalidOperationException("External texture retirement requires a closed frame.");
        }
        while (m_textureRetirements.Count != 0 || m_deferredResources.Any(static resource => resource.completion is not null))
        {
            ProcessDeferredResources(force: false);
            SubmitRetirementFrame();
        }
    }

    /// <summary>
    /// Shuts down BGFX after releasing all active and queued backend resources.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The caller is not on the owner thread, rendering is active, or retirement cannot complete.
    /// A failed retirement retains the device and its dependencies for diagnosis and a safe retry.
    /// </exception>
    public void Dispose()
    {
        if (m_retirementComplete)
        {
            return;
        }

        EnsureApiThread();
        if (!m_retirementStarted && (m_activeEncoder is not null || m_activeGraph is not null))
        {
            throw new InvalidOperationException("Cannot dispose BGFX while a render graph or encoder is active.");
        }

        if (!m_retirementStarted && m_frameOpen)
        {
            try
            {
                EndFrame();
            }
            catch (Exception failure)
            {
                throw new RetirementPendingException("BGFX frame closure is still owned by the device.", failure);
            }
        }

        m_retirementStarted = true;
        try
        {
            if (!m_disposed)
            {
                ResetPreviousViews();

                foreach (BgfxWindowSurfaceResource surface in m_windowSurfaces.Values)
                {
                    surface.retirement.pending.Add(surface.frameBuffer);
                    surface.retirement.closing = true;
                    if (!m_surfaceRetirements.Contains(surface.retirement))
                    {
                        m_surfaceRetirements.Add(surface.retirement);
                    }
                }
                m_windowSurfaces.Clear();
                DrainWindowSurfaceRetirementsForShutdown();

                foreach (bgfx.TextureHandle texture in m_persistentTextures.Values)
                {
                    EnqueueDestroy(DeferredResource.ForTexture(texture));
                }

                foreach (BgfxBufferResource buffer in m_persistentBuffers.Values)
                {
                    EnqueueDestroy(DeferredResource.ForBuffer(buffer));
                }

                foreach (BgfxPipelineResource pipeline in m_graphicsPipelines.Values)
                {
                    EnqueuePipelineDestroy(pipeline);
                    if (pipeline.vertexLayoutHandle.Valid)
                    {
                        EnqueueDestroy(DeferredResource.ForVertexLayout(pipeline.vertexLayoutHandle));
                    }
                }

                foreach (BgfxPipelineResource pipeline in m_computePipelines.Values)
                {
                    EnqueuePipelineDestroy(pipeline);
                }

                foreach (CachedGraphFrameBuffer cached in m_graphFrameBufferCache)
                {
                    EnqueueDestroy(DeferredResource.ForFrameBuffer(cached.handle));
                }

                foreach (PooledTransientTexture pooled in m_transientTexturePool)
                {
                    EnqueueDestroy(DeferredResource.ForTexture(pooled.handle));
                }

                foreach (PooledTransientBuffer pooled in m_transientBufferPool)
                {
                    EnqueueDestroy(DeferredResource.ForBuffer(pooled.resource));
                }

                m_persistentTextures.Clear();
                m_externalTextures.Clear();
                m_persistentTextureDescriptors.Clear();
                m_persistentBuffers.Clear();
                m_graphicsPipelines.Clear();
                m_computePipelines.Clear();
                m_windowSurfaces.Clear();
                m_graphFrameBufferCache.Clear();
                m_transientTexturePool.Clear();
                m_transientBufferPool.Clear();
                DrainDeferredResourcesForShutdown();
                string? closureFailure = GetManagedResourceClosureFailure();
                if (closureFailure is not null)
                {
                    throw new InvalidOperationException(closureFailure);
                }

                nativeContext.shutdown();
                m_disposed = true;
            }

            List<Exception> failures = [];
            foreach (KeyValuePair<ulong, PendingTextureReadback> pending in m_textureReadbacks.ToArray())
            {
                try
                {
                    NativeMemory.Free((void*)pending.Value.data);
                    m_textureReadbacks.Remove(pending.Key);
                }
                catch (Exception exception)
                {
                    failures.Add(exception);
                }
            }
            if (failures.Count == 1)
            {
                ExceptionDispatchInfo.Capture(failures[0]).Throw();
            }
            if (failures.Count > 1)
            {
                throw new AggregateException("BGFX shutdown or owned-resource cleanup failed.", failures);
            }
            m_module.Dispose();
            m_process.Release(m_processGeneration);
            m_retirementComplete = true;
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception failure)
        {
            throw new RetirementPendingException(
                "BGFX device retirement is still owned; retain the device and its dependencies for retry.",
                failure
            );
        }
    }

    private void EnqueueDestroy(DeferredResource resource)
        => m_deferredResources.Add(
            resource with
            {
                eligibleSubmission = checked(m_submissionSequence + (ulong)m_deferredDestroyFrames)
            }
        );

    private void EnqueuePipelineDestroy(BgfxPipelineResource pipeline) => EnqueueDestroy(DeferredResource.ForProgram(pipeline.program));

    private void ProcessDeferredResources(bool force)
    {
        if (m_deferredResources.Count == 0)
        {
            return;
        }

        for (int index = 0; index < m_deferredResources.Count;)
        {
            DeferredResource resource = m_deferredResources[index];
            if (!force && resource.eligibleSubmission > m_submissionSequence)
            {
                index++;
                continue;
            }

            switch (resource.kind)
            {
                case DeferredResourceKind.Texture:
                    nativeContext.destroy_texture(new bgfx.TextureHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.FrameBuffer:
                    nativeContext.destroy_frame_buffer(new bgfx.FrameBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.VertexBuffer:
                    nativeContext.destroy_vertex_buffer(new bgfx.VertexBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.IndexBuffer:
                    nativeContext.destroy_index_buffer(new bgfx.IndexBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.DynamicVertexBuffer:
                    nativeContext.destroy_dynamic_vertex_buffer(new bgfx.DynamicVertexBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.DynamicIndexBuffer:
                    nativeContext.destroy_dynamic_index_buffer(new bgfx.DynamicIndexBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.IndirectBuffer:
                    nativeContext.destroy_indirect_buffer(new bgfx.IndirectBufferHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.Program:
                    nativeContext.destroy_program(new bgfx.ProgramHandle { idx = resource.index });
                    break;
                case DeferredResourceKind.VertexLayout:
                    nativeContext.destroy_vertex_layout(new bgfx.VertexLayoutHandle { idx = resource.index });
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(resource));
            }

            if (resource.completion is { } completion)
            {
                m_textureRetirements.Enqueue((checked(m_submissionSequence + 1), completion));
            }
            m_deferredResources.RemoveAt(index);
        }
    }

    private void DrainDeferredResourcesForShutdown()
    {
        // Complete destruction frames without drawing against an already reset view.
        while (m_deferredResources.Count != 0)
        {
            SubmitRetirementFrame();
            ProcessDeferredResources(force: false);
        }

        for (int frame = 0; frame < m_deferredDestroyFrames; frame++)
        {
            SubmitRetirementFrame();
        }
        while (m_textureRetirements.Count != 0)
        {
            SubmitRetirementFrame();
        }
    }

    private string? GetManagedResourceClosureFailure()
    {
        if (m_activeEncoder is not null
            || m_activeGraph is not null
            || m_graphFrameBuffers.Count != 0
            || m_graphTextures.Count != 0
            || m_transientTextureSlots.Count != 0
            || m_transientTextureSlotDescriptors.Count != 0
            || m_transientTexturePool.Count != 0
            || m_graphFrameBufferCache.Count != 0
            || m_graphBuffers.Count != 0
            || m_transientBufferSlots.Count != 0
            || m_transientBufferPool.Count != 0
            || m_persistentTextures.Count != 0
            || m_persistentTextureDescriptors.Count != 0
            || m_persistentBuffers.Count != 0
            || m_graphicsPipelines.Count != 0
            || m_computePipelines.Count != 0
            || m_windowSurfaces.Count != 0
            || m_surfaceRetirements.Count != 0
            || m_textureRetirements.Count != 0
            || m_externalTextures.Count != 0
            || m_deferredResources.Count != 0
        ) {
            return "BGFX shutdown detected a non-empty managed resource ownership graph.";
        }

        return null;
    }

    private enum DeferredResourceKind
    {
        Texture,
        FrameBuffer,
        VertexBuffer,
        IndexBuffer,
        DynamicVertexBuffer,
        DynamicIndexBuffer,
        IndirectBuffer,
        Program,
        VertexLayout
    }

    private readonly record struct DeferredResource(
        DeferredResourceKind kind,
        ushort index,
        ulong eligibleSubmission,
        TaskCompletionSource? completion = null
    ) {
        /// <summary>
        /// Creates a deferred resource record for the supplied texture handle.
        /// </summary>
        /// <param name="texture">
        /// The texture consumed by for texture; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The validated deferred resource that represents the completed operation.
        /// </returns>
        public static DeferredResource ForTexture(bgfx.TextureHandle texture) => new(DeferredResourceKind.Texture, texture.idx, 0);

        /// <summary>
        /// Creates a deferred resource record for the supplied frame buffer handle.
        /// </summary>
        /// <param name="frameBuffer">
        /// The frame buffer consumed by for frame buffer; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The validated deferred resource that represents the completed operation.
        /// </returns>
        public static DeferredResource ForFrameBuffer(bgfx.FrameBufferHandle frameBuffer)
            => new(DeferredResourceKind.FrameBuffer, frameBuffer.idx, 0);

        /// <summary>
        /// Creates a deferred resource record for the supplied buffer handle.
        /// </summary>
        /// <param name="buffer">
        /// The buffer consumed by for buffer; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The validated deferred resource that represents the completed operation.
        /// </returns>
        public static DeferredResource ForBuffer(BgfxBufferResource buffer)
            => new(
                buffer.kind switch
                {
                    BgfxBufferKind.Vertex => DeferredResourceKind.VertexBuffer,
                    BgfxBufferKind.Index => DeferredResourceKind.IndexBuffer,
                    BgfxBufferKind.DynamicVertex => DeferredResourceKind.DynamicVertexBuffer,
                    BgfxBufferKind.DynamicIndex => DeferredResourceKind.DynamicIndexBuffer,
                    BgfxBufferKind.Indirect => DeferredResourceKind.IndirectBuffer,
                    _ => throw new ArgumentOutOfRangeException(nameof(buffer))
                },
                buffer.nativeIndex,
                0
            );

        /// <summary>
        /// Creates a deferred resource record for the supplied program handle.
        /// </summary>
        /// <param name="program">
        /// The program consumed by for program; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The validated deferred resource that represents the completed operation.
        /// </returns>
        public static DeferredResource ForProgram(bgfx.ProgramHandle program) => new(DeferredResourceKind.Program, program.idx, 0);

        /// <summary>
        /// Creates a deferred resource record for the supplied vertex layout handle.
        /// </summary>
        /// <param name="layout">
        /// The layout consumed by for vertex layout; ownership remains with the caller unless explicitly stated otherwise.
        /// </param>
        /// <returns>
        /// The validated deferred resource that represents the completed operation.
        /// </returns>
        public static DeferredResource ForVertexLayout(bgfx.VertexLayoutHandle layout)
            => new(DeferredResourceKind.VertexLayout, layout.idx, 0);
    }
}
