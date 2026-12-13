using System;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Integration.BrowserWasm32.Bgfx.Runtime;
using Inno.Integration.MacOSArm64.Bgfx.Runtime;
using Inno.Integration.WindowsX64.Bgfx.Runtime;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

public sealed class BgfxSurfaceIntegrationTests
{
    [Fact]
    public void EachIntegrationValidatesItsOwnAbiAndRole()
    {
        var windows = new WindowsX64BgfxSurfaceIntegration();
        var macOS = new MacOSArm64BgfxSurfaceIntegration();
        var browser = new BrowserWasm32BgfxSurfaceIntegration();
        var win32 = new PlatformNativeHandleID(PlatformNativeHandleID.WIN32);
        var cocoa = new PlatformNativeHandleID(PlatformNativeHandleID.COCOA);
        var canvas = new PlatformNativeHandleID(PlatformNativeHandleID.BROWSER_CANVAS);
        Assert.Equal(
            (nint)42,
            windows.Resolve(
                new PlatformNativeHandles((nint)42, handleKind: win32),
                BgfxSurfaceRole.Primary
            ).windowHandle
        );
        Assert.True(windows.supportsAdditionalSurfaces);
        Assert.True(
            macOS.Resolve(
                new PlatformNativeHandles((nint)42, handleKind: cocoa),
                BgfxSurfaceRole.Additional
            ).supportsSrgbReset
        );
        Assert.False(
            browser.Resolve(
                new PlatformNativeHandles((nint)42, handleKind: canvas),
                BgfxSurfaceRole.Primary
            ).supportsSrgbReset
        );
        Assert.False(browser.supportsAdditionalSurfaces);
        Assert.Throws<NotSupportedException>(() => windows.Resolve(
            new PlatformNativeHandles((nint)42, handleKind: cocoa),
            BgfxSurfaceRole.Primary
        ));
        Assert.Throws<NotSupportedException>(() => browser.Resolve(
            new PlatformNativeHandles((nint)42, handleKind: canvas),
            BgfxSurfaceRole.Additional
        ));
        Assert.Throws<ArgumentOutOfRangeException>(() => windows.Resolve(
            new PlatformNativeHandles((nint)42, handleKind: win32),
            (BgfxSurfaceRole)99
        ));
        Assert.Throws<ArgumentException>(() => windows.Resolve(
            new PlatformNativeHandles(0, handleKind: win32),
            BgfxSurfaceRole.Primary
        ));
    }

    [Fact]
    public void ProvidersRequireAnExplicitBorrowedIntegration()
    {
        Assert.Throws<ArgumentNullException>(() => new BgfxRenderingBackendProvider(null!));
        Assert.Throws<ArgumentException>(() => new BgfxSurfaceDescriptor(0, 0, false));
    }
}
