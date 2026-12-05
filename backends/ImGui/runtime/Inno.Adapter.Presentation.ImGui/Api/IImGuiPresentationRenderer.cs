using Inno.Rendering;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Consumes ImGui draw data, contributes render passes and lends texture tokens to one presentation context.
/// </summary>
public interface IImGuiPresentationRenderer : IPlatformImGuiRenderer, IRenderFrameGraphContributor
{
    /// <summary>
    /// Registers a borrowed device texture for drawing.
    /// </summary>
    /// <param name="texture">
    /// Live texture from the associated rendering device.
    /// </param>
    /// <returns>
    /// Token valid until it is unregistered or the renderer retires.
    /// </returns>
    ImGuiTextureHandle RegisterTexture(PersistentTextureHandle texture);

    /// <summary>
    /// Releases a drawing token while preserving its source texture.
    /// </summary>
    /// <param name="texture">
    /// Token issued by this renderer.
    /// </param>
    /// <returns>
    /// True when a registered token was released.
    /// </returns>
    bool UnregisterTexture(ImGuiTextureHandle texture);
}
