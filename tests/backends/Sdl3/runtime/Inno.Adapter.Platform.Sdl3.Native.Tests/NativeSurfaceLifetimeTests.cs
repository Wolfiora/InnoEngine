using System;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Platform;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed class NativeSurfaceLifetimeTests
{
    [Fact]
    public void DisposedWindowRejectsBorrowingItsNativeSurface()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(NativeSurfaceLifetimeTests) + "." + nameof(DisposedWindowRejectsBorrowingItsNativeSurface)
        )) {
            return;
        }
        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Native surface lifetime test",
            width = 32,
            height = 32,
            visible = false
        });
        INativeWindowSurface surface = window;
        Assert.Equal(
            new PlatformNativeHandleID(OperatingSystem.IsWindows() ? PlatformNativeHandleID.WIN32 : PlatformNativeHandleID.COCOA),
            surface.nativeHandles.handleKind
        );
        Assert.NotEqual(nint.Zero, surface.nativeHandles.windowHandle);
        window.Dispose();
        Assert.Throws<ObjectDisposedException>(() => surface.nativeHandles);
    }
}
