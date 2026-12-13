using System;

namespace Inno.Scripting.Execution;

/// <summary>
/// Carries a detached game image from a single admitted execution generation.
/// </summary>
/// <param name="identity">
/// The authenticated generation that rendered the image.
/// </param>
/// <param name="frameNumber">
/// The one-based frame sequence within the generation.
/// </param>
/// <param name="width">
/// The image width in pixels.
/// </param>
/// <param name="height">
/// The image height in pixels.
/// </param>
/// <param name="pixels">
/// Top-down, tightly packed sRGB RGBA8 bytes. The producer owns this memory until transfer completes.
/// </param>
public sealed record ScriptExecutionRenderedFrame(
    ScriptExecutionIdentity identity,
    long frameNumber,
    int width,
    int height,
    ReadOnlyMemory<byte> pixels
) {
    /// <summary>
    /// Maximum size in bytes of one detached game image.
    /// </summary>
    public const int PIXEL_BYTES_LIMIT = ScriptExecutionChannel.FRAME_LIMIT;

    internal static int GetPixelSize(
        int width,
        int height
    ) {
        if (width <= 0 || height <= 0 || width > PIXEL_BYTES_LIMIT / 4 / height)
        {
            return 0;
        }
        return width * height * 4;
    }
}
