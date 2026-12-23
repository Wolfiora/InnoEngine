using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Composites isolated model targets with one engine-owned premultiplied-alpha program.
/// </summary>
internal sealed class RenderLayerCompositor : IDisposable
{
    private static readonly RenderPhaseID PHASE = new("inno.runtime.model-composition");
    private static readonly RenderPhaseID OVERLAY_PHASE = new("inno.runtime.output-overlay");
    private static readonly RenderBindingID TEXTURE = new("s_tex");

    private static readonly float[] IDENTITY =
    [
        1f, 0f, 0f, 0f,
        0f, 1f, 0f, 0f,
        0f, 0f, 1f, 0f,
        0f, 0f, 0f, 1f
    ];

    private static readonly RenderBufferUploadDescriptor OVERLAY_VERTICES = new(20, RenderBufferUsage.Vertex, vertexLayout);

    private readonly IRenderDevice m_device;
    private readonly IRenderLayerCompositionProgramProvider? m_programProvider;
    private GraphicsPipelineHandle m_pipeline;
    private GraphicsPipelineHandle m_outputTransferPipeline;
    private PersistentBufferHandle m_vertices;
    private PersistentBufferHandle m_indices;
    private bool m_disposed;

    internal RenderLayerCompositor(
        IRenderDevice device,
        IRenderLayerCompositionProgramProvider? programProvider
    ) {
        ArgumentNullException.ThrowIfNull(device);
        m_device = device;
        m_programProvider = programProvider;
    }

    /// <summary>
    /// Releases the engine-owned shader pipeline and fullscreen quad buffers.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        if (m_indices.isValid)
        {
            m_device.DestroyBuffer(m_indices);
        }
        if (m_vertices.isValid)
        {
            m_device.DestroyBuffer(m_vertices);
        }
        if (m_pipeline.isValid)
        {
            m_device.DestroyGraphicsPipeline(m_pipeline);
        }
        if (m_outputTransferPipeline.isValid)
        {
            m_device.DestroyGraphicsPipeline(m_outputTransferPipeline);
        }
        m_indices = default;
        m_vertices = default;
        m_pipeline = default;
        m_outputTransferPipeline = default;
        m_disposed = true;
    }

    internal void AddPasses(
        RenderGraphBuilder graph,
        string name,
        IReadOnlyList<RenderTextureHandle> layers,
        OverlayStage? overlays,
        RenderTextureHandle output,
        RenderViewport viewport,
        RenderTextureFormat layerFormat
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Count == 0 && overlays is null)
        {
            throw new ArgumentException("Composition requires at least one layer.", nameof(layers));
        }
        EnsureResources();
        bool needsOutputTransfer = !output.isValid && !m_device.primaryPresentationEncodesSrgb;
        if (needsOutputTransfer)
        {
            EnsureOutputTransferPipeline();
        }
        if (needsOutputTransfer && layers.Count == 1 && overlays is null)
        {
            AddOutputTransfer(graph, name, layers[0], viewport);
            return;
        }
        RenderTextureHandle compositionTarget = output;
        RenderViewport compositionViewport = viewport;
        if (needsOutputTransfer)
        {
            compositionTarget = graph.CreateTexture(
                $"{name}/Composition",
                new RenderTextureDescriptor(
                    viewport.width,
                    viewport.height,
                    layerFormat,
                    RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled
                )
            );
            compositionViewport = new RenderViewport(0, 0, viewport.width, viewport.height);
        }
        if (layers.Count == 0)
        {
            RasterPassBuilder background = graph.AddRasterPass(
                $"{name}/Background",
                PHASE,
                0,
                static (
                    _,
                    _
                ) => {}
            );
            if (compositionTarget.isValid)
            {
                background.UseColorAttachment(compositionTarget, 0, RenderLoadAction.Clear, RenderStoreAction.Store, default);
            }
            else
            {
                background.ClearPresentationTarget(default).HasSideEffect();
            }
        }
        for (int index = 0; index < layers.Count; index++)
        {
            if (!layers[index].isValid)
            {
                throw new ArgumentException("Composition contains an invalid layer.", nameof(layers));
            }
            var data = new PassData(m_pipeline, m_vertices, m_indices, layers[index], compositionViewport);
            RasterPassBuilder pass = graph.AddRasterPass(
                $"{name}/Layer {index + 1}",
                PHASE,
                data,
                static (
                    value,
                    context
                ) => DrawFullscreen(value, context)
            );
            pass.SetViewTransform(IDENTITY, IDENTITY);
            pass.ReadTexture(layers[index]);
            if (compositionTarget.isValid)
            {
                pass.UseColorAttachment(
                    compositionTarget,
                    0,
                    index == 0 ? RenderLoadAction.Clear : RenderLoadAction.Load,
                    RenderStoreAction.Store,
                    default
                );
            }
            else
            {
                if (index == 0)
                {
                    pass.ClearPresentationTarget(default);
                }
                pass.HasSideEffect();
            }
        }
        for (int index = 0; index < (overlays?.layers.Count ?? 0); index++)
        {
            var target = new OverlayTarget(compositionTarget, compositionViewport, layerFormat);
            AddOverlay(graph, $"{name}/Overlay {index + 1}", overlays!.layers[index], overlays, target);
        }
        if (needsOutputTransfer)
        {
            AddOutputTransfer(graph, name, compositionTarget, viewport);
        }
    }

    private static RenderVertexLayout vertexLayout => RenderOverlayDraw.vertexLayout;

    private void AddOverlay(
        RenderGraphBuilder graph,
        string name,
        OverlayLayer layer,
        OverlayStage stage,
        OverlayTarget target
    ) {
        using RenderGraphMutationScope mutation = graph.BeginMutationScope();
        try
        {
            if (layer.overlay.draws is { } draws)
            {
                AddGeometry(graph, name, draws, layer.overlay.destination, target);
            }
            else
            {
                RenderTextureHandle source = AddOverlaySource(graph, name, layer, stage, target.format);
                AddOverlayComposite(graph, name, layer.overlay, source, target, stage.uploads);
            }
            RenderGraphValidationResult validation = graph.Validate();
            if (!validation.isValid)
            {
                string codes = string.Join(", ", validation.diagnostics.Select(static diagnostic => diagnostic.code).Distinct());
                stage.reject(layer, $"a layer the frame graph rejected ({codes})");
                return;
            }
            mutation.Commit();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            stage.reject(layer, $"a layer that failed to record: {exception.Message}");
        }
    }

    private void AddGeometry(
        RenderGraphBuilder graph,
        string name,
        IReadOnlyList<RenderOverlayDraw> draws,
        RenderViewport destination,
        OverlayTarget target
    ) {
        int x = target.viewport.x + destination.x;
        int y = target.viewport.y + destination.y;
        RasterPassBuilder pass = graph.AddRasterPass(
            name,
            OVERLAY_PHASE,
            (pipeline: m_pipeline, draws, x, y, destination),
            static (
                value,
                context
            ) =>
            {
                foreach (RenderOverlayDraw draw in value.draws)
                {
                    RenderViewport clip = draw.clip;
                    context.commands.SetViewport(value.x, value.y, value.destination.width, value.destination.height);
                    context.commands.SetScissor(value.x + clip.x, value.y + clip.y, clip.width, clip.height);
                    context.commands.BindGraphicsPipeline(value.pipeline);
                    context.commands.BindVertexBuffer(draw.vertices);
                    context.commands.BindIndexBuffer(draw.indices);
                    context.commands.BindTexture(TEXTURE, draw.texture);
                    context.commands.DrawIndexed(draw.indexCount);
                }
            }
        );
        pass.SetViewTransform(IDENTITY, IDENTITY);
        if (target.texture.isValid)
        {
            pass.UseColorAttachment(target.texture, 0, RenderLoadAction.Load, RenderStoreAction.Store, default);
        }
        else
        {
            pass.HasSideEffect();
        }
    }

    private void AddOverlayComposite(
        RenderGraphBuilder graph,
        string name,
        RenderOverlay overlay,
        RenderTextureHandle source,
        OverlayTarget target,
        IRenderFrameUploadService uploads
    ) {
        uint tint = 0x00FF_FFFFu | ((uint)MathF.Round(overlay.opacity * byte.MaxValue) << 24);
        RenderBufferSlice vertices = uploads.UploadBuffer(
            OVERLAY_VERTICES,
            CreateVertices(m_device.capabilities.originBottomLeft, tint),
            $"{name} Vertices"
        );
        var destination = new RenderViewport(
            target.viewport.x + overlay.destination.x,
            target.viewport.y + overlay.destination.y,
            overlay.destination.width,
            overlay.destination.height
        );
        var data = new OverlayPassData(m_pipeline, vertices, m_indices, source, destination);
        RasterPassBuilder pass = graph.AddRasterPass(
            name,
            OVERLAY_PHASE,
            data,
            static (
                value,
                context
            ) => DrawOverlay(value, context)
        );
        pass.SetViewTransform(IDENTITY, IDENTITY);
        pass.ReadTexture(source);
        if (target.texture.isValid)
        {
            pass.UseColorAttachment(target.texture, 0, RenderLoadAction.Load, RenderStoreAction.Store, default);
        }
        else
        {
            pass.HasSideEffect();
        }
    }

    private void EnsureResources()
    {
        if (m_pipeline.isValid)
        {
            return;
        }
        IRenderLayerCompositionProgramProvider provider = m_programProvider
            ?? throw new InvalidOperationException("The rendering host has no layer composition program provider.");
        GraphicsPipelineDescriptor descriptor = provider.CreateDescriptor(m_device.capabilities, vertexLayout);
        GraphicsPipelineHandle pipeline = m_device.CreateGraphicsPipeline(descriptor, "Render Model Composition");
        PersistentBufferHandle vertices = default;
        PersistentBufferHandle indices = default;
        try
        {
            vertices = m_device.CreateBuffer(
                new PersistentBufferDescriptor(new RenderBufferDescriptor(4, 20, RenderBufferUsage.Vertex), vertexLayout),
                CreateVertices(m_device.capabilities.originBottomLeft, uint.MaxValue),
                "Render Model Composition Vertices"
            );
            indices = m_device.CreateBuffer(
                new PersistentBufferDescriptor(
                    new RenderBufferDescriptor(6, sizeof(ushort), RenderBufferUsage.Index),
                    indexFormat: RenderIndexFormat.UInt16
                ),
                [0, 0, 1, 0, 2, 0, 0, 0, 2, 0, 3, 0],
                "Render Model Composition Indices"
            );
        }
        catch
        {
            if (indices.isValid)
            {
                m_device.DestroyBuffer(indices);
            }
            if (vertices.isValid)
            {
                m_device.DestroyBuffer(vertices);
            }
            m_device.DestroyGraphicsPipeline(pipeline);
            throw;
        }
        m_pipeline = pipeline;
        m_vertices = vertices;
        m_indices = indices;
    }

    private void EnsureOutputTransferPipeline()
    {
        if (m_outputTransferPipeline.isValid)
        {
            return;
        }
        IRenderLayerCompositionProgramProvider provider = m_programProvider
            ?? throw new InvalidOperationException("The rendering host has no layer composition program provider.");
        GraphicsPipelineDescriptor descriptor = provider.CreateOutputTransferDescriptor(
            m_device.capabilities,
            vertexLayout
        );
        m_outputTransferPipeline = m_device.CreateGraphicsPipeline(descriptor, "Render Model Output Transfer");
    }

    private void AddOutputTransfer(
        RenderGraphBuilder graph,
        string name,
        RenderTextureHandle source,
        RenderViewport viewport
    ) {
        var data = new PassData(m_outputTransferPipeline, m_vertices, m_indices, source, viewport);
        RasterPassBuilder transfer = graph.AddRasterPass(
            $"{name}/Output Transfer",
            PHASE,
            data,
            static (
                value,
                context
            ) => DrawFullscreen(value, context)
        );
        transfer.SetViewTransform(IDENTITY, IDENTITY);
        transfer.ReadTexture(source);
        transfer.ClearPresentationTarget(default);
        transfer.HasSideEffect();
    }

    private static RenderTextureHandle AddOverlaySource(
        RenderGraphBuilder graph,
        string name,
        OverlayLayer layer,
        OverlayStage stage,
        RenderTextureFormat format
    ) {
        if (layer.overlay.recordLayer is not { } record)
        {
            return graph.ImportTexture(name, layer.texture, layer.descriptor!);
        }
        var descriptor = new RenderTextureDescriptor(
            layer.overlay.destination.width,
            layer.overlay.destination.height,
            format,
            RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled
        );
        RenderTextureHandle target = graph.CreateTexture($"{name} Layer", descriptor);
        record(new RenderOverlayLayerContext(graph, target, descriptor, layer.output, stage.uploads, stage.resources));
        return target;
    }

    private static void DrawFullscreen(
        PassData value,
        RenderPassContext context
    ) {
        context.commands.SetViewport(value.viewport.x, value.viewport.y, value.viewport.width, value.viewport.height);
        context.commands.SetScissor(value.viewport.x, value.viewport.y, value.viewport.width, value.viewport.height);
        context.commands.BindGraphicsPipeline(value.pipeline);
        context.commands.BindVertexBuffer(value.vertices);
        context.commands.BindIndexBuffer(value.indices);
        context.commands.BindTexture(TEXTURE, value.source);
        context.commands.DrawIndexed(6);
    }

    private static void DrawOverlay(
        OverlayPassData value,
        RenderPassContext context
    ) {
        context.commands.SetViewport(value.viewport.x, value.viewport.y, value.viewport.width, value.viewport.height);
        context.commands.SetScissor(value.viewport.x, value.viewport.y, value.viewport.width, value.viewport.height);
        context.commands.BindGraphicsPipeline(value.pipeline);
        context.commands.BindVertexBuffer(value.vertices);
        context.commands.BindIndexBuffer(value.indices);
        context.commands.BindTexture(TEXTURE, value.source);
        context.commands.DrawIndexed(6);
    }

    private static byte[] CreateVertices(
        bool originBottomLeft,
        uint color
    ) {
        var bytes = new byte[4 * 20];
        float top = originBottomLeft ? 1f : 0f;
        float bottom = originBottomLeft ? 0f : 1f;
        WriteVertex(0, -1f, 1f, 0f, top);
        WriteVertex(1, 1f, 1f, 1f, top);
        WriteVertex(2, 1f, -1f, 1f, bottom);
        WriteVertex(3, -1f, -1f, 0f, bottom);
        return bytes;

        void WriteVertex(
            int index,
            float x,
            float y,
            float u,
            float v
        ) {
            Span<byte> value = bytes.AsSpan(index * 20, 20);
            BinaryPrimitives.WriteSingleLittleEndian(value, x);
            BinaryPrimitives.WriteSingleLittleEndian(value[4..], y);
            BinaryPrimitives.WriteSingleLittleEndian(value[8..], u);
            BinaryPrimitives.WriteSingleLittleEndian(value[12..], v);
            BinaryPrimitives.WriteUInt32LittleEndian(value[16..], color);
        }
    }

    internal readonly record struct OverlayLayer(
        string sourceName,
        RenderOverlayContext output,
        RenderOverlay overlay,
        PersistentTextureHandle texture,
        RenderTextureDescriptor? descriptor
    );

    internal sealed record OverlayStage(
        IReadOnlyList<OverlayLayer> layers,
        IRenderFrameUploadService uploads,
        IRenderResourceService resources,
        Action<OverlayLayer, string> reject
    );

    private readonly record struct OverlayTarget(
        RenderTextureHandle texture,
        RenderViewport viewport,
        RenderTextureFormat format
    );

    private sealed record OverlayPassData(
        GraphicsPipelineHandle pipeline,
        RenderBufferSlice vertices,
        PersistentBufferHandle indices,
        RenderTextureHandle source,
        RenderViewport viewport
    );

    private sealed record PassData(
        GraphicsPipelineHandle pipeline,
        PersistentBufferHandle vertices,
        PersistentBufferHandle indices,
        RenderTextureHandle source,
        RenderViewport viewport
    );
}
