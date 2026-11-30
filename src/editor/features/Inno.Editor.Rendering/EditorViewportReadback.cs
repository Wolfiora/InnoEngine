using Inno.Rendering;

namespace Inno.Editor.Rendering;

/// <summary>
/// Identifies the rendered viewport frame copied to CPU memory.
/// </summary>
/// <param name="output">
/// The viewport and output generation that supplied the pixels.
/// </param>
/// <param name="frameIndex">
/// The render frame in which the copy was recorded.
/// </param>
/// <param name="pixels">
/// The immutable mip-zero texture pixels.
/// </param>
public sealed record EditorViewportReadback(
    EditorViewportOutput output,
    ulong frameIndex,
    RenderTextureReadbackResult pixels
);
