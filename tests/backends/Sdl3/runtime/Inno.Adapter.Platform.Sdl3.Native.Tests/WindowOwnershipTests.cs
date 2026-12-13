using System;
using System.Threading.Tasks;
using Xunit;
using Inno.Integration.WindowsX64.Sdl3;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class WindowOwnershipTests
{
    [Fact]
    public void ClosingOutOfOrderRetiresOnlyTheOwningApplicationRegistrations()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(WindowOwnershipTests) + "." + nameof(ClosingOutOfOrderRetiresOnlyTheOwningApplicationRegistrations)
        )) {
            return;
        }

        using var first = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using var second = new Sdl3PlatformApplication(NativeHostFixture.Create());
        var extension = new Extension();
        using IDisposable old = first.RegisterExtension(extension);
        Assert.Throws<InvalidOperationException>(() => first.RegisterExtension(extension));
        Assert.Throws<InvalidOperationException>(() => Task.Run(old.Dispose).GetAwaiter().GetResult());
        Sdl3WindowOperations operations = first.windowOperations;
        using var module = new Sdl3NativeModule();
        int retiredRedraws = 0;
        uint liveRedraw = 0;
        first.redrawRequested += _ => retiredRedraws++;
        second.redrawRequested += id => liveRedraw = id;
        QueueRedraw(module);
        first.Dispose();
        module.context.PumpEvents();
        Assert.Equal(0, retiredRedraws);
        Assert.Equal(13u, liveRedraw);
        Assert.Equal(1, extension.disposals);
        Assert.Throws<ObjectDisposedException>(() => first.RegisterExtension(extension));
        Assert.Throws<ObjectDisposedException>(() => operations.CreateWindow(new PlatformWindowOptions(), false));
        Assert.Empty(second.GetWindows());

        using var reopened = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using IDisposable current = reopened.RegisterExtension(extension);
        old.Dispose();
        Assert.Throws<InvalidOperationException>(() => reopened.RegisterExtension(extension));
        second.Dispose();
        Assert.Equal(1, extension.disposals);
        reopened.Dispose();
        Assert.Equal(2, extension.disposals);
    }

    [Fact]
    public void ApplicationDirectoryContainsOnlyCreatedOrAdoptedWindows()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(WindowOwnershipTests) + "." + nameof(ApplicationDirectoryContainsOnlyCreatedOrAdoptedWindows)
        )) {
            return;
        }

        using var module = new Sdl3NativeModule();
        using var first = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using var second = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = first.CreateWindow(new PlatformWindowOptions
        {
            title = "Owned surface",
            width = 40,
            height = 40,
            visible = false
        });
        Assert.Single(first.GetWindows());
        Assert.Empty(second.GetWindows());
        window.Dispose();
        Assert.Empty(first.GetWindows());
        Assert.True(module.context.Raw.GetWindowFromId(window.windowID) is null);
    }

    [Fact]
    public void AdoptedWindowIsInvalidatedBeforeItsOriginalOwnerDestroysIt()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(WindowOwnershipTests) + "." + nameof(AdoptedWindowIsInvalidatedBeforeItsOriginalOwnerDestroysIt)
        )) {
            return;
        }

        using var module = new Sdl3NativeModule();
        using var app = new Sdl3PlatformApplication(NativeHostFixture.Create());
        ReadOnlySpan<byte> title = "Borrowed surface\0"u8;
        SDLWindow* native;
        fixed (byte* bytes = title)
        {
            native = module.context.Raw.CreateWindow((sbyte*)bytes, 40, 40, (ulong)SDLWindowFlags.Hidden);
        }
        Assert.True(native is not null);
        uint id = module.context.Raw.GetWindowId(native);
        try
        {
            Sdl3PlatformWindow borrowed = app.AdoptWindow((nint)native);
            Assert.Single(app.GetWindows());
            Assert.Throws<ArgumentException>(() => app.AdoptWindow((nint)native));
            app.ReleaseWindow(borrowed);
            Assert.Empty(app.GetWindows());
            Assert.True(borrowed.isClosed);
            Assert.Equal(0, borrowed.sdlWindowHandle);
            Assert.Throws<ObjectDisposedException>(() => borrowed.nativeHandles);
            Assert.True(module.context.Raw.GetWindowFromId(id) is not null);
            borrowed.Dispose();
            Assert.True(module.context.Raw.GetWindowFromId(id) is not null);
        }
        finally
        {
            module.context.Raw.DestroyWindow(native);
        }
        Assert.True(module.context.Raw.GetWindowFromId(id) is null);
    }

    [Fact]
    public void CrossApplicationReleaseAndCrossThreadCreationAreRejected()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(WindowOwnershipTests) + "." + nameof(CrossApplicationReleaseAndCrossThreadCreationAreRejected)
        )) {
            return;
        }

        using var first = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using var second = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = first.CreateWindow(new PlatformWindowOptions
        {
            title = "Thread owner",
            width = 40,
            height = 40,
            visible = false
        });
        Assert.Throws<ArgumentException>(() => second.ReleaseWindow(window));
        Assert.Throws<InvalidOperationException>(
            () => Task.Run(() => first.CreateWindow(new PlatformWindowOptions())).GetAwaiter().GetResult()
        );
        Assert.Single(first.GetWindows());
    }

    private static void QueueRedraw(Sdl3NativeModule module)
        => Task.Run(() =>
        {
            SDLEvent exposed = default;
            exposed.Window.Type = SDLEventType.WindowExposed;
            exposed.Window.WindowID = 13;
            exposed.Window.Data1 = 1;
            Assert.NotEqual(0, module.context.Raw.PushEvent(&exposed));
        }).GetAwaiter().GetResult();

    private sealed class Extension : ISdl3ApplicationExtension
    {
        internal int disposals;

        public void ProcessNativeEvent(
            Sdl3PlatformApplication application,
            scoped ReadOnlySpan<byte> nativeEventData
        ) {}

        public void PrepareLiveResizeWindow(
            Sdl3PlatformApplication application,
            uint windowID
        ) {}

        public void OnApplicationDisposing(Sdl3PlatformApplication application) => disposals++;
    }
}
