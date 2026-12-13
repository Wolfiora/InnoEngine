using System;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Platform;

namespace Inno.Integration.BrowserWasm32.Sdl3;

/// <summary>
/// Provides the Browser SDK, native surface and focus policies for the shared SDL backend.
/// </summary>
public sealed class BrowserWasm32Sdl3HostIntegration : ISdl3HostIntegration
{
    private readonly PlatformNativeHandleID m_handleKind = new(PlatformNativeHandleID.BROWSER_CANVAS);

    /// <inheritdoc/>
    public Sdl3HostCapabilities capabilities { get; } = new(multipleWindows: false, liveResize: false);

    /// <inheritdoc/>
    public void ConfigureInitialization(Sdl3WindowOperations operations) {}

    /// <inheritdoc/>
    public nint CreateWindow(
        Sdl3WindowOperations operations,
        PlatformWindowOptions options
    ) => operations.CreateWindow(options, requireOpenGl: true);

    /// <inheritdoc/>
    public PlatformNativeHandles ResolveNativeSurface(
        Sdl3WindowOperations operations,
        nint windowHandle
    ) {
        nint selector = operations.ReadSurfaceProperty(windowHandle, "SDL.window.emscripten.canvas_id\0"u8, stringProperty: true);
        if (selector == 0)
        {
            throw new InvalidOperationException("SDL did not provide a browser canvas selector.");
        }
        return new PlatformNativeHandles(selector, handleKind: m_handleKind);
    }

    /// <inheritdoc/>
    public bool GetInitialFocus(
        Sdl3WindowOperations operations,
        nint windowHandle
    ) {
        if (windowHandle == 0)
        {
            throw new ArgumentException("A live SDL window is required.", nameof(windowHandle));
        }
        return false;
    }
}
