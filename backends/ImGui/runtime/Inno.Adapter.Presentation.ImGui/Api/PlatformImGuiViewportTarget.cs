using Inno.Adapter.Platform;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Describes one detached ImGui viewport without exposing SDL or graphics-backend handles.
/// </summary>
public sealed class PlatformImGuiViewportTarget
{
    /// <summary>
    /// Describes a window borrowed by the renderer through completion of viewport retirement.
    /// </summary>
    /// <param name="viewportID">
    /// Stable ImGui viewport identity.
    /// </param>
    /// <param name="windowID">
    /// Window identity assigned by its platform.
    /// </param>
    /// <param name="nativeHandles">
    /// Native surface handles borrowed from the platform owner.
    /// </param>
    /// <param name="width">
    /// Current framebuffer width in pixels.
    /// </param>
    /// <param name="height">
    /// Current framebuffer height in pixels.
    /// </param>
    public PlatformImGuiViewportTarget(
        uint viewportID,
        uint windowID,
        PlatformNativeHandles nativeHandles,
        int width,
        int height
    ) {
        this.viewportID = viewportID;
        this.windowID = windowID;
        this.nativeHandles = nativeHandles;
        this.width = width;
        this.height = height;
    }

    /// <summary>
    /// Gets the stable Dear ImGui viewport identity.
    /// </summary>
    public uint viewportID { get; }

    /// <summary>
    /// Gets the platform window identity.
    /// </summary>
    public uint windowID { get; }

    /// <summary>
    /// Gets backend-neutral native-window integration handles.
    /// </summary>
    public PlatformNativeHandles nativeHandles { get; }

    /// <summary>
    /// Gets the current framebuffer width.
    /// </summary>
    public int width { get; private set; }

    /// <summary>
    /// Gets the current framebuffer height.
    /// </summary>
    public int height { get; private set; }

    /// <summary>
    /// Publishes a new drawable size before the owning platform requests renderer synchronization.
    /// </summary>
    /// <param name="width">
    /// Framebuffer width in pixels.
    /// </param>
    /// <param name="height">
    /// Framebuffer height in pixels.
    /// </param>
    public void Resize(
        int width,
        int height
    ) {
        this.width = width;
        this.height = height;
    }
}
