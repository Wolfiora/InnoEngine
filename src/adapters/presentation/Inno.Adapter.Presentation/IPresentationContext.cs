using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Inno.Platform;
using Inno.Rendering;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Defines the backend-neutral lifecycle used by a graphical composition host.
/// </summary>
public interface IPresentationContext : IRenderFrameGraphContributor, IDisposable
{
    /// <summary>
    /// Gets the text-entry request from the focused presentation control after rendering, or null.
    /// The host arbitrates with game surfaces and applies the request through the platform application.
    /// Presentation code must not independently start or stop platform text entry.
    /// </summary>
    PlatformTextInputRequest? textInputRequest { get; }

    /// <summary>
    /// Retires presentation resources that need the live renderer and platform dispatcher to finish releasing.
    /// </summary>
    /// <returns>
    /// A task that completes before the host can dispose the shared adapters.
    /// </returns>
    Task RetireAsync() => Task.CompletedTask;

    /// <summary>
    /// Resolves the platform window that owns a presentation viewport.
    /// </summary>
    /// <param name="viewportID">
    /// The presentation viewport identity.
    /// </param>
    /// <param name="windowID">
    /// The owning platform window identity when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the viewport has a live platform window.
    /// </returns>
    bool TryGetWindowID(
        uint viewportID,
        out uint windowID
    );

    /// <summary>
    /// Disables or redirects backend-owned layout-file persistence.
    /// </summary>
    /// <param name="filePath">
    /// Layout path, or <see langword="null"/> when the host persists layout text itself.
    /// </param>
    void SetLayoutFile(string? filePath);

    /// <summary>
    /// Loads complete layout text captured by the host.
    /// </summary>
    /// <param name="settings">
    /// Layout text, or an empty value when no layout exists.
    /// </param>
    void LoadLayout(string? settings);

    /// <summary>
    /// Captures complete layout text when persistence is required.
    /// </summary>
    /// <param name="settings">
    /// Complete layout text when capture succeeds.
    /// </param>
    /// <param name="force">
    /// Whether to capture even when the backend did not mark the layout dirty.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when layout text was captured.
    /// </returns>
    bool TryCaptureLayout(
        out string settings,
        bool force = false
    );

    /// <summary>
    /// Builds one presentation frame by invoking the host draw callback.
    /// </summary>
    /// <param name="drawFrame">
    /// Callback that emits presentation commands for the current frame.
    /// </param>
    /// <param name="prepareFrame">
    /// Optional synchronous preparation after the owned context and display metrics are selected,
    /// before frame creation. Failure prevents drawing and no partial frame is published.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The draw callback is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Another frame operation is active on this context.
    /// </exception>
    void RenderFrame(
        Action drawFrame,
        Action? prepareFrame = null
    );

    /// <summary>
    /// Registers a persistent render texture for presentation drawing.
    /// </summary>
    /// <param name="texture">
    /// Texture owned by the active rendering-device generation.
    /// </param>
    /// <returns>
    /// An opaque presentation token.
    /// </returns>
    PresentationTextureHandle RegisterTexture(PersistentTextureHandle texture);

    /// <summary>
    /// Releases a presentation token without taking ownership of the source texture.
    /// </summary>
    /// <param name="texture">
    /// Previously allocated presentation token.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the token was registered and released.
    /// </returns>
    bool UnregisterTexture(PresentationTextureHandle texture);

    /// <summary>
    /// Draws a registered texture in the active presentation surface.
    /// </summary>
    /// <param name="texture">
    /// Opaque presentation texture token.
    /// </param>
    /// <param name="size">
    /// Destination size in logical presentation units.
    /// </param>
    void DrawImage(
        PresentationTextureHandle texture,
        Vector2 size
    );

    /// <summary>
    /// Draws an interactive runtime image with an independently focusable control.
    /// </summary>
    /// <param name="id">
    /// Unique host-owned rendering identity; draw it at most once in a frame.
    /// </param>
    /// <param name="texture">
    /// Borrowed registered presentation texture.
    /// </param>
    /// <param name="size">
    /// Positive finite image size in logical pixels.
    /// </param>
    /// <remarks>
    /// Owner-thread drawing only. The backend owns transient focus state; no runtime session is retained.
    /// </remarks>
    void DrawViewport(
        string id,
        PresentationTextureHandle texture,
        Vector2 size
    );

    /// <summary>
    /// Captures the final focus and bounds of images drawn in the most recently completed frame.
    /// </summary>
    /// <returns>
    /// An immutable copied snapshot; omitted images cannot retain input focus.
    /// </returns>
    /// <remarks>
    /// Call on the presentation owner thread after RenderFrame. Later controls and popups affect this result.
    /// </remarks>
    IReadOnlyList<PresentationViewportInput> CaptureViewportInput();
}
