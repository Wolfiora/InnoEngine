using System;
using System.Collections.Generic;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

/// <summary>
/// One producer-owned color layer admitted onto a rendering output after its world color and before presentation.
/// </summary>
/// <remarks>
/// The overlay is UI-neutral: a producer either submits a texture it owns through
/// <see cref="IRenderResourceService.AcquireTexture"/>, which the runtime only borrows for the current graph, or draws
/// into a transient graph layer through <see cref="RenderOverlayLayerContext"/>.
/// Indexed draws blend directly onto the destination to avoid premultiplying an intermediate layer twice.
/// The texture holds straight-alpha color sampled in linear space; use an sRGB format for sRGB-encoded bytes.
/// The stage premultiplies the sample, multiplies it by <see cref="opacity"/>, and blends with
/// <c>One, OneMinusSourceAlpha</c> into the output composition before any presentation transfer.
/// </remarks>
public sealed class RenderOverlay
{
    /// <summary>
    /// Creates a frame-local batch of textured triangles drawn in submission order.
    /// </summary>
    /// <param name="outputID">
    /// Target output identity.
    /// </param>
    /// <param name="version">
    /// Monotonic submission revision for this source and output.
    /// </param>
    /// <param name="destination">
    /// Output-local viewport in physical pixels.
    /// </param>
    /// <param name="draws">
    /// Ordered draw commands with destination-local scissor rectangles.
    /// </param>
    public RenderOverlay(
        string outputID,
        long version,
        RenderViewport destination,
        IReadOnlyList<RenderOverlayDraw> draws
    ) : this(outputID, version, destination, 1f)
    {
        ArgumentNullException.ThrowIfNull(draws);
        ArgumentOutOfRangeException.ThrowIfZero(draws.Count);
        foreach (RenderOverlayDraw draw in draws)
        {
            if (!draw.vertices.isValid || !draw.indices.isValid || !draw.texture.isValid || draw.indexCount <= 0
                || draw.clip.x > destination.width - draw.clip.width || draw.clip.y > destination.height - draw.clip.height
            ) {
                throw new ArgumentException("Invalid overlay geometry or scissor rectangle.", nameof(draws));
            }
        }
        this.draws = [.. draws];
    }

    private RenderOverlay(
        string outputID,
        long version,
        RenderViewport destination,
        float opacity
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputID);
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        if (!float.IsFinite(opacity) || opacity < 0f || opacity > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "Opacity must be finite and between zero and one.");
        }
        this.outputID = outputID;
        this.version = version;
        this.destination = destination;
        this.opacity = opacity;
    }

    /// <summary>
    /// Creates an overlay submission for one output.
    /// </summary>
    /// <param name="outputID">
    /// Stable identity of the output view, such as an Editor viewport ID or the primary Player output.
    /// </param>
    /// <param name="textureID">
    /// Producer-owned raw texture acquired through the rendering resource service.
    /// </param>
    /// <param name="version">
    /// Content version; it must equal the texture revision and never decrease for the same source, output and texture.
    /// </param>
    /// <param name="destination">
    /// Top-left, output-local physical-pixel rectangle. Producers apply logical-to-pixel scale before submission.
    /// </param>
    /// <param name="opacity">
    /// Uniform alpha multiplier in the inclusive range zero to one.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The output identity or texture identity is empty.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The version is negative or opacity is not a finite value in the inclusive range zero to one.
    /// </exception>
    public RenderOverlay(
        string outputID,
        RenderPersistentResourceID textureID,
        long version,
        RenderViewport destination,
        float opacity = 1f
    ) : this(outputID, version, destination, opacity)
    {
        if (!textureID.isValid)
        {
            throw new ArgumentException("An overlay requires a producer-owned texture identity.", nameof(textureID));
        }
        this.textureID = textureID;
    }

    /// <summary>
    /// Creates an overlay whose source draws its content into a transient layer of the current frame graph.
    /// </summary>
    /// <param name="outputID">
    /// Stable identity of the output view, such as an Editor viewport ID or the primary Player output.
    /// </param>
    /// <param name="version">
    /// Content version; it must never decrease for the same source and output.
    /// </param>
    /// <param name="destination">
    /// Top-left, output-local physical-pixel rectangle; it also defines the layer extent.
    /// </param>
    /// <param name="recordLayer">
    /// Frame-scoped callback that records passes writing <see cref="RenderOverlayLayerContext.layer"/>.
    /// The runtime releases it after the frame.
    /// </param>
    /// <param name="opacity">
    /// Uniform alpha multiplier in the inclusive range zero to one.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The output identity is empty.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The layer callback is missing.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The version is negative or opacity is not a finite value in the inclusive range zero to one.
    /// </exception>
    public RenderOverlay(
        string outputID,
        long version,
        RenderViewport destination,
        Action<RenderOverlayLayerContext> recordLayer,
        float opacity = 1f
    ) : this(outputID, version, destination, opacity)
    {
        ArgumentNullException.ThrowIfNull(recordLayer);
        this.recordLayer = recordLayer;
    }

    /// <summary>
    /// Gets the stable output view identity this overlay targets.
    /// </summary>
    public string outputID { get; }

    /// <summary>
    /// Gets the producer-owned texture identity the runtime borrows for one graph; it is unset for a layer overlay.
    /// </summary>
    public RenderPersistentResourceID textureID { get; }

    /// <summary>
    /// Gets the callback that records a layer overlay, or <see langword="null"/> for a texture overlay.
    /// </summary>
    public Action<RenderOverlayLayerContext>? recordLayer { get; }

    /// <summary>
    /// Gets the content version; for a texture overlay it must match the live texture revision.
    /// </summary>
    public long version { get; }

    /// <summary>
    /// Gets the output-local physical-pixel destination rectangle.
    /// </summary>
    public RenderViewport destination { get; }

    /// <summary>
    /// Gets the uniform alpha multiplier.
    /// </summary>
    public float opacity { get; }

    internal IReadOnlyList<RenderOverlayDraw>? draws { get; }
}
