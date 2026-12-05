using System;
using System.Numerics;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Manages Dear ImGui frame lifecycle and rendering integration for a platform window.
/// </summary>
public sealed partial class PlatformImGuiContext : IPlatformImGuiContext
{
    /// <summary>
    /// Resolves the SDL window currently owned by an ImGui viewport.
    /// </summary>
    /// <param name="viewportID">
    /// The ImGui viewport identity.
    /// </param>
    /// <param name="windowID">
    /// The SDL window identity when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the viewport has a live SDL window.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the presentation context has been disposed.
    /// </exception>
    public partial bool TryGetWindowID(
        uint viewportID,
        out uint windowID
    );

    /// <summary>
    /// Registers or replaces a context-owned text face before the first frame, merging only the bundled icons.
    /// </summary>
    /// <param name="style">
    /// The composable style represented by the supplied font.
    /// </param>
    /// <param name="filePath">
    /// Path to a caller-provided TrueType or OpenType font containing the required language glyphs.
    /// </param>
    /// <param name="fontSizePixels">
    /// Positive, finite, unscaled font size in pixels.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown after the first ImGui frame has started.
    /// </exception>
    public partial void RegisterFontStyle(
        ImGuiFontStyle style,
        string filePath,
        float fontSizePixels = 16f
    );

    /// <summary>
    /// Sets the ImGui layout file used by this context.
    /// </summary>
    /// <param name="filePath">
    /// Absolute or relative layout file path, or <see langword="null"/> to disable persistence.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown after the first ImGui frame has started.
    /// </exception>
    public partial void SetIniFile(string? filePath);

    /// <summary>
    /// Loads Dear ImGui layout settings from an application-owned text document.
    /// </summary>
    /// <param name="settings">
    /// The Dear ImGui layout text, or an empty string when no layout exists.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown after the first ImGui frame has started.
    /// </exception>
    public partial void LoadIniSettings(string? settings);

    /// <summary>
    /// Captures Dear ImGui layout settings when the layout is dirty or when capture is explicitly forced.
    /// </summary>
    /// <param name="settings">
    /// The complete Dear ImGui layout text when capture succeeds.
    /// </param>
    /// <param name="force">
    /// Whether to capture even when Dear ImGui did not request persistence.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when layout text was captured.
    /// </returns>
    public partial bool TryCaptureIniSettings(
        out string settings,
        bool force = false
    );

    /// <summary>
    /// Renders one ImGui frame by running the provided draw callback.
    /// </summary>
    /// <param name="drawFrame">
    /// Draw callback that issues ImGui commands for this frame.
    /// </param>
    /// <param name="prepareFrame">
    /// Optional preparation after context and display metrics selection, before native frame creation.
    /// </param>
    /// <returns>
    /// Borrowed <c>ImDrawData</c> valid until the next frame or context retirement; the caller must not free it.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// This context has retired.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A frame operation is already active. Callbacks must balance their own drawing scopes.
    /// </exception>
    /// <exception cref="AggregateException">
    /// A callback failed and its owned native frame also failed to retire.
    /// </exception>
    public partial nint RenderFrame(
        Action drawFrame,
        Action? prepareFrame = null
    );

    /// <summary>
    /// Draws a renderer-registered texture without exposing a native ImGui texture identifier.
    /// </summary>
    /// <param name="texture">
    /// Opaque token allocated by the active presentation backend.
    /// </param>
    /// <param name="size">
    /// Displayed size in logical ImGui pixels.
    /// </param>
    /// <param name="uv0">
    /// Top-left texture coordinate.
    /// </param>
    /// <param name="uv1">
    /// Bottom-right texture coordinate.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="texture"/> is invalid.
    /// </exception>
    public unsafe partial void DrawImage(
        ImGuiTextureHandle texture,
        Vector2 size,
        Vector2 uv0 = default,
        Vector2 uv1 = default
    );

    /// <summary>
    /// Releases all unmanaged/native resources associated with this ImGui context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A frame operation is still using this context. No resources are released by this rejection.
    /// </exception>
    public partial void Dispose();
}
