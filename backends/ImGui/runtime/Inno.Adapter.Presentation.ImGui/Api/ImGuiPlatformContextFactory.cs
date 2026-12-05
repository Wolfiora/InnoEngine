using Inno.Platform;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Creates platform integration for an explicitly selected ImGui renderer.
/// </summary>
/// <param name="application">
/// Application that owns the window and event delivery.
/// </param>
/// <param name="window">
/// Live primary window borrowed from that application.
/// </param>
/// <param name="flags">
/// Presentation features requested by the product.
/// </param>
/// <param name="interaction">
/// Input conventions selected by the product.
/// </param>
/// <param name="renderer">
/// Remains owned by the caller on failure. The returned context owns it on success.
/// </param>
/// <returns>
/// The platform context responsible for retiring the renderer and its borrowed windows.
/// </returns>
public delegate IPlatformImGuiContext ImGuiPlatformContextFactory(
    IPlatformApplication application,
    IPlatformWindow window,
    ImGuiContextFlags flags,
    ImGuiInteractionOptions interaction,
    IPlatformImGuiRenderer renderer
);
