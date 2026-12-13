using System;
using Inno.Rendering;

namespace Inno.Rendering.Runtime;

/// <summary>
/// One producer-owned color texture admitted onto a rendering output after its world color and before presentation.
/// </summary>
/// <remarks>
/// The overlay is UI-neutral: any producer can translate its own frame model into textures it owns through
/// <see cref="IRenderResourceService.AcquireTexture"/>. The runtime only borrows the texture for the current graph.
/// The texture holds straight-alpha color sampled in linear space; use an sRGB format for sRGB-encoded bytes.
/// The stage premultiplies the sample, multiplies it by <see cref="opacity"/>, and blends with
/// <c>One, OneMinusSourceAlpha</c> into the output composition before any presentation transfer.
/// </remarks>
public sealed class RenderOverlay
{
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
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputID);
        if (!textureID.isValid)
        {
            throw new ArgumentException("An overlay requires a producer-owned texture identity.", nameof(textureID));
        }
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        if (!float.IsFinite(opacity) || opacity < 0f || opacity > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(opacity), opacity, "Opacity must be finite and between zero and one.");
        }
        this.outputID = outputID;
        this.textureID = textureID;
        this.version = version;
        this.destination = destination;
        this.opacity = opacity;
    }

    /// <summary>
    /// Gets the stable output view identity this overlay targets.
    /// </summary>
    public string outputID { get; }

    /// <summary>
    /// Gets the producer-owned texture identity the runtime borrows for one graph.
    /// </summary>
    public RenderPersistentResourceID textureID { get; }

    /// <summary>
    /// Gets the content version that must match the live texture revision.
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
}
