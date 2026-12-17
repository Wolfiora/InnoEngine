using System;
using Inno.Rendering;

namespace Inno.Benchmark.Rendering.Fixtures;

/// <summary>
/// Counts persistent texture operations without issuing any GPU work.
/// </summary>
public sealed class CountingRenderDevice : RenderDevice, IRenderDevice
{
    /// <summary>
    /// Gets the number of textures created by this device.
    /// </summary>
    public int creates { get; private set; }

    /// <summary>
    /// Gets the number of texture uploads requested from this device.
    /// </summary>
    public int uploads { get; private set; }

    /// <inheritdoc/>
    public GraphicsCapabilities capabilities { get; } = CreateCapabilities();

    /// <inheritdoc/>
    public override uint generation => 1;

    /// <inheritdoc/>
    public RenderPresentationSize? primaryPresentationSize { get; private set; } = new(64, 64);

    /// <inheritdoc/>
    public bool primaryPresentationEncodesSrgb => true;

    /// <inheritdoc/>
    public void SetPrimaryPresentationSize(RenderPresentationSize? size) => primaryPresentationSize = size;

    /// <inheritdoc/>
    public void SetVerticalSync(bool enabled) {}

    /// <inheritdoc/>
    public void BeginFrame() {}

    /// <inheritdoc/>
    public uint EndFrame() => 1;

    /// <inheritdoc/>
    public void Execute(
        CompiledRenderGraph graph,
        ulong frameIndex
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public PersistentTextureHandle CreateTexture(
        RenderTextureDescriptor descriptor,
        string name
    ) => CreatePersistentTextureHandle((ulong)++creates);

    /// <inheritdoc/>
    public void UpdateTexture(
        PersistentTextureHandle texture,
        ReadOnlySpan<byte> data,
        int mipLevel = 0,
        int arrayLayer = 0
    ) => uploads++;

    /// <inheritdoc/>
    public void DestroyTexture(PersistentTextureHandle texture) {}

    /// <inheritdoc/>
    public void Dispose() {}

    /// <inheritdoc/>
    public void UpdateTextureRegion(
        PersistentTextureHandle texture,
        RenderTextureRegion region,
        ReadOnlySpan<byte> data
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public RenderTextureReadbackHandle BeginTextureReadback(
        PersistentTextureHandle texture,
        int mipLevel = 0
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public bool TryGetTextureReadback(
        RenderTextureReadbackHandle readback,
        out RenderTextureReadbackResult? result
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public bool CancelTextureReadback(RenderTextureReadbackHandle readback) => throw new NotSupportedException();

    /// <inheritdoc/>
    public PersistentBufferHandle CreateBuffer(
        PersistentBufferDescriptor descriptor,
        ReadOnlySpan<byte> initialData,
        string name
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public void UpdateBuffer(
        PersistentBufferHandle buffer,
        ReadOnlySpan<byte> data,
        int startElement = 0
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public void DestroyBuffer(PersistentBufferHandle buffer) => throw new NotSupportedException();

    /// <inheritdoc/>
    public GraphicsPipelineHandle CreateGraphicsPipeline(
        GraphicsPipelineDescriptor descriptor,
        string name
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public void DestroyGraphicsPipeline(GraphicsPipelineHandle pipeline) => throw new NotSupportedException();

    /// <inheritdoc/>
    public ComputePipelineHandle CreateComputePipeline(
        ComputePipelineDescriptor descriptor,
        string name
    ) => throw new NotSupportedException();

    /// <inheritdoc/>
    public void DestroyComputePipeline(ComputePipelineHandle pipeline) => throw new NotSupportedException();

    /// <summary>
    /// Creates the synthetic device profile used by both rendering and shader measurements.
    /// </summary>
    /// <returns>
    /// An independent capability snapshot with the benchmark texture formats and limits.
    /// </returns>
    public static GraphicsCapabilities CreateCapabilities()
    {
        RenderTextureFormat[] formats = Enum.GetValues<RenderTextureFormat>();
        return new GraphicsCapabilities(
            GraphicsApi.metal,
            GraphicsCapability.None,
            new GraphicsLimits(256, 8, 8_192, 16),
            formats,
            formats,
            formats,
            formats,
            originBottomLeft: false,
            homogeneousDepth: false
        );
    }
}
