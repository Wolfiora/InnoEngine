using System;
using System.Collections.Generic;
using System.Numerics;
using Inno.Platform;

namespace Inno.Adapter.Presentation.ImGui;

/// <summary>
/// Owns a window-bound ImGui context and retires its renderer after all window borrows end.
/// </summary>
public interface IPlatformImGuiContext : IDisposable
{
    /// <summary>
    /// Gets the text input request from the focused control after drawing.
    /// </summary>
    PlatformTextInputRequest? textInputRequest { get; }

    /// <summary>
    /// Resolves the platform window currently owned by an ImGui viewport.
    /// </summary>
    /// <param name="viewportID">
    /// The ImGui viewport identity.
    /// </param>
    /// <param name="windowID">
    /// The platform window identity when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the viewport has a live platform window.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the presentation context has been disposed.
    /// </exception>
    bool TryGetWindowID(
        uint viewportID,
        out uint windowID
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
    void SetIniFile(string? filePath);

    /// <summary>
    /// Loads Dear ImGui layout settings from an application-owned text document.
    /// </summary>
    /// <param name="settings">
    /// The Dear ImGui layout text, or an empty string when no layout exists.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// Thrown after the first ImGui frame has started.
    /// </exception>
    void LoadIniSettings(string? settings);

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
    bool TryCaptureIniSettings(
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
    nint RenderFrame(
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
    void DrawImage(
        ImGuiTextureHandle texture,
        Vector2 size,
        Vector2 uv0 = default,
        Vector2 uv1 = default
    );

    /// <summary>
    /// Draws one independently focusable runtime image during the current owner-thread frame.
    /// </summary>
    /// <param name="id">
    /// Unique rendering identity, drawn once per frame.
    /// </param>
    /// <param name="texture">
    /// Borrowed registered texture.
    /// </param>
    /// <param name="size">
    /// Positive finite logical image size.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// There is no active frame or the identity was already drawn.
    /// </exception>
    void DrawViewport(
        string id,
        ImGuiTextureHandle texture,
        Vector2 size
    );

    /// <summary>
    /// Copies final image focus after every control and popup in the frame has been evaluated.
    /// </summary>
    /// <returns>
    /// Immutable backend-neutral data that remains readable after the next frame or context disposal.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Drawing is still in progress.
    /// </exception>
    IReadOnlyList<PresentationViewportInput> CaptureViewportInput();
}
