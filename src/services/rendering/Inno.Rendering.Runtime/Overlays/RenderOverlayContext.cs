using System;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Describes the output an overlay source is asked to cover in the current frame.
/// </summary>
public sealed class RenderOverlayContext
{
    internal RenderOverlayContext(
        string outputID,
        int width,
        int height,
        ulong frameIndex
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputID);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        this.outputID = outputID;
        this.width = width;
        this.height = height;
        this.frameIndex = frameIndex;
    }

    /// <summary>
    /// Gets the stable output view identity.
    /// </summary>
    public string outputID { get; }

    /// <summary>
    /// Gets the output width in physical pixels.
    /// </summary>
    public int width { get; }

    /// <summary>
    /// Gets the output height in physical pixels.
    /// </summary>
    public int height { get; }

    /// <summary>
    /// Gets the rendering frame being recorded.
    /// </summary>
    public ulong frameIndex { get; }
}
