namespace Inno.Rendering;

/// <summary>
/// Standard blend factor combinations.
/// </summary>
public enum RenderBlendMode
{
    /// <summary>
    /// Replace the destination.
    /// </summary>
    Opaque,
    /// <summary>
    /// Composite straight alpha.
    /// </summary>
    Alpha,
    /// <summary>
    /// Add the source scaled by alpha.
    /// </summary>
    Additive,
    /// <summary>
    /// Composite premultiplied alpha.
    /// </summary>
    Premultiplied
}
