using System;

namespace Inno.Rendering;

/// <summary>
/// Selects one render destination without exposing a swapchain or framebuffer handle.
/// </summary>
public readonly record struct RenderTarget
{
    /// <summary>
    /// Creates an offscreen render target.
    /// </summary>
    /// <param name="texture">
    /// Persistent offscreen texture description.
    /// </param>
    public RenderTarget(RenderTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        this.kind = RenderTargetKind.Texture;
        this.texture = texture;
    }

    /// <summary>
    /// Gets the target kind.
    /// </summary>
    public RenderTargetKind kind { get; }

    /// <summary>
    /// Gets the offscreen texture, or <see langword="null"/> for the backbuffer.
    /// </summary>
    public RenderTexture? texture { get; }
}

/// <summary>
/// Identifies whether a request renders to the main swapchain or an offscreen target.
/// </summary>
public enum RenderTargetKind
{
    /// <summary>
    /// Main application window swapchain.
    /// </summary>
    Backbuffer,
    /// <summary>
    /// Persistent offscreen render texture.
    /// </summary>
    Texture
}
