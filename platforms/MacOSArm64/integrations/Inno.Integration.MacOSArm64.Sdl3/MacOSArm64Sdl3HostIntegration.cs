using System;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Platform;

namespace Inno.Integration.MacOSArm64.Sdl3;

/// <summary>
/// Provides the MacOS SDK, native surface and focus policies for the shared SDL backend.
/// </summary>
public sealed class MacOSArm64Sdl3HostIntegration : ISdl3HostIntegration
{
    private readonly PlatformNativeHandleID m_handleKind = new(PlatformNativeHandleID.COCOA);

    /// <inheritdoc/>
    public Sdl3HostCapabilities capabilities { get; } = new(multipleWindows: true, liveResize: true);

    /// <inheritdoc/>
    public void ConfigureInitialization(Sdl3WindowOperations operations) => operations.SetHint("SDL_MAC_PRESS_AND_HOLD", "0");

    /// <inheritdoc/>
    public nint CreateWindow(
        Sdl3WindowOperations operations,
        PlatformWindowOptions options
    ) => operations.CreateWindow(options, requireOpenGl: false);

    /// <inheritdoc/>
    public PlatformNativeHandles ResolveNativeSurface(
        Sdl3WindowOperations operations,
        nint windowHandle
    ) {
        nint surface = operations.ReadSurfaceProperty(windowHandle, "SDL.window.cocoa.window\0"u8, stringProperty: false);
        if (surface == 0)
        {
            throw new InvalidOperationException("SDL did not provide the required MacOS surface.");
        }
        return new PlatformNativeHandles(surface, handleKind: m_handleKind);
    }

    /// <inheritdoc/>
    public bool GetInitialFocus(
        Sdl3WindowOperations operations,
        nint windowHandle
    ) => operations.ReadFocus(windowHandle);
}
