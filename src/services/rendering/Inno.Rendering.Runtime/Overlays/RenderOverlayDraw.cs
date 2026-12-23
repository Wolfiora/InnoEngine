using Inno.Rendering;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Describes indexed triangles composited directly over an output with the shared layer shader.
/// The producer retains all buffers and the texture until frame execution completes.
/// </summary>
/// <param name="vertices">
/// Clip-space positions, texture coordinates and straight sRGB vertex colors in <see cref="vertexLayout"/>.
/// </param>
/// <param name="indices">
/// Indices into the vertex buffer.
/// </param>
/// <param name="indexCount">
/// Number of indices to draw.
/// </param>
/// <param name="texture">
/// Straight-alpha texture sampled in linear space.
/// </param>
/// <param name="clip">
/// Physical scissor rectangle relative to the destination.
/// </param>
public readonly record struct RenderOverlayDraw(
    PersistentBufferHandle vertices,
    PersistentBufferHandle indices,
    int indexCount,
    PersistentTextureHandle texture,
    RenderViewport clip
) {
    /// <summary>
    /// Gets the interleaved vertex layout of the composition program.
    /// </summary>
    public static RenderVertexLayout vertexLayout { get; } = new(
        [
            new RenderVertexAttribute(RenderVertexSemantic.Position, RenderVertexFormat.Float2),
            new RenderVertexAttribute(RenderVertexSemantic.TextureCoordinate0, RenderVertexFormat.Float2),
            new RenderVertexAttribute(RenderVertexSemantic.Color0, RenderVertexFormat.UInt8Normalized4)
        ]
    );
}
