using System;
using System.Runtime.InteropServices;
using Xunit;
using Inno.Integration.WindowsX64.Sdl3;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class Sdl3WindowOperationsTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void CreationPreservesOptionsAndLeavesRegistrationToTheOwner(
        bool resizable,
        bool highPixelDensity
    ) {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(Sdl3WindowOperationsTests)
            + "."
            + nameof(CreationPreservesOptionsAndLeavesRegistrationToTheOwner)
            + "."
            + resizable
            + "."
            + highPixelDensity
        )) {
            return;
        }

        using var module = new Sdl3NativeModule();
        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        Sdl3WindowOperations operations = application.windowOperations;
        var options = new PlatformWindowOptions
        {
            title = "Shared SDL creation",
            width = 83,
            height = 47,
            visible = false,
            resizable = resizable,
            highPixelDensity = highPixelDensity
        };
        SDLWindow* native = (SDLWindow*)operations.CreateWindow(options, requireOpenGl: false);
        uint id = module.context.Raw.GetWindowId(native);
        try
        {
            Assert.Empty(application.GetWindows());
            Assert.Equal(options.title, Marshal.PtrToStringUTF8((nint)module.context.Raw.GetWindowTitle(native)));
            int width;
            int height;
            Assert.NotEqual((byte)0, module.context.Raw.GetWindowSize(native, &width, &height));
            Assert.Equal(options.width, width);
            Assert.Equal(options.height, height);
            SDLWindowFlags flags = (SDLWindowFlags)module.context.Raw.GetWindowFlags(native);
            Assert.True((flags & SDLWindowFlags.Hidden) != 0);
            Assert.Equal(resizable, (flags & SDLWindowFlags.Resizable) != 0);
            Assert.Equal(highPixelDensity, (flags & SDLWindowFlags.HighPixelDensity) != 0);
            Assert.Equal((flags & SDLWindowFlags.InputFocus) != 0, operations.ReadFocus((nint)native));
        }
        finally
        {
            module.context.Raw.DestroyWindow(native);
        }
        Assert.True(module.context.Raw.GetWindowFromId(id) is null);
    }

    [Fact]
    public void InvalidInputFailsBeforeCreatingAWindow()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(Sdl3WindowOperationsTests) + "." + nameof(InvalidInputFailsBeforeCreatingAWindow)
        )) {
            return;
        }

        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        Sdl3WindowOperations operations = application.windowOperations;
        Assert.Throws<ArgumentOutOfRangeException>(() => operations.CreateWindow(
            new PlatformWindowOptions { width = 0 },
            requireOpenGl: false
        ));
        Assert.Throws<ArgumentException>(() => operations.ReadFocus(0));
    }
}
