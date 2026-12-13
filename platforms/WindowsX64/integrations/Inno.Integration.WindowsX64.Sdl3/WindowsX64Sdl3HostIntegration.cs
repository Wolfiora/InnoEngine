using System;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Platform;

namespace Inno.Integration.WindowsX64.Sdl3;

/// <summary>
/// Provides the Windows SDK, native surface and focus policies for the shared SDL backend.
/// </summary>
public sealed class WindowsX64Sdl3HostIntegration : ISdl3HostIntegration
{
    private readonly PlatformNativeHandleID m_handleKind = new(PlatformNativeHandleID.WIN32);

    /// <inheritdoc/>
    public Sdl3HostCapabilities capabilities { get; } = new(multipleWindows: true, liveResize: true);

    /// <inheritdoc/>
    public void ConfigureInitialization(Sdl3WindowOperations operations) {}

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
        nint surface = operations.ReadSurfaceProperty(windowHandle, "SDL.window.win32.hwnd\0"u8, stringProperty: false);
        if (surface == 0)
        {
            throw new InvalidOperationException("SDL did not provide the required Windows surface.");
        }
        return new PlatformNativeHandles(surface, handleKind: m_handleKind);
    }

    /// <inheritdoc/>
    public bool GetInitialFocus(
        Sdl3WindowOperations operations,
        nint windowHandle
    ) => operations.ReadFocus(windowHandle);
}
