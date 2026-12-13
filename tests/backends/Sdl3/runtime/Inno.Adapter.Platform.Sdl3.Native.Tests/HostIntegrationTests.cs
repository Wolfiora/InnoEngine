using System;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Integration.WindowsX64.Sdl3;
using Inno.Native.Sdl3;
using Inno.Platform;
using Inno.Testing.Sdl3;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Inno.Adapter.Platform.Sdl3.Native.Tests;

public sealed unsafe class HostIntegrationTests
{
    [Fact]
    public void MissingHostIsRejectedBeforeSdkInitialization()
    {
        Assert.Throws<ArgumentNullException>(() => new Sdl3PlatformApplication(null!));
        Assert.Throws<ArgumentNullException>(() => new Sdl3PlatformBackendProvider(null!));
    }

    [Fact]
    public void WrappingFailureDestroysOnlyTheNewlyOwnedWindow()
    {
        if (NativeWindowTestHost.RunIfRequired(nameof(HostIntegrationTests) + "." + nameof(WrappingFailureDestroysOnlyTheNewlyOwnedWindow)))
        {
            return;
        }

        using var module = new Sdl3NativeModule();
        var host = new FailingHost(module);
        using var app = new Sdl3PlatformApplication(host);
        Assert.Throws<InvalidOperationException>(() => app.CreateWindow(new PlatformWindowOptions
        {
            title = "Failed surface",
            width = 40,
            height = 40,
            visible = false
        }));
        Assert.Empty(app.GetWindows());
        Assert.True(module.context.Raw.GetWindowFromId(host.lastID) is null);
    }

    [Fact]
    public void SingleWindowCapabilityRejectsCreationBeforeCallingHostAgain()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(HostIntegrationTests) + "." + nameof(SingleWindowCapabilityRejectsCreationBeforeCallingHostAgain)
        )) {
            return;
        }

        using var module = new Sdl3NativeModule();
        var host = new FailingHost(module) { failSurface = false };
        using var app = new Sdl3PlatformApplication(host);
        using Sdl3PlatformWindow window = app.CreateWindow(new PlatformWindowOptions
        {
            title = "Single surface",
            width = 40,
            height = 40,
            visible = false
        });
        Assert.Throws<NotSupportedException>(() => app.CreateWindow(new PlatformWindowOptions()));
        Assert.Equal(1, host.calls);
    }

    private sealed class FailingHost(Sdl3NativeModule module) : ISdl3HostIntegration
    {
        private readonly ISdl3HostIntegration m_inner = NativeHostFixture.Create();
        internal bool failSurface = true;
        internal uint lastID;
        internal int calls;
        public Sdl3HostCapabilities capabilities { get; } = new(multipleWindows: false, liveResize: false);

        public void ConfigureInitialization(Sdl3WindowOperations operations) => m_inner.ConfigureInitialization(operations);

        public nint CreateWindow(
            Sdl3WindowOperations operations,
            PlatformWindowOptions options
        ) {
            calls++;
            nint handle = m_inner.CreateWindow(operations, options);
            lastID = module.context.Raw.GetWindowId((SDLWindow*)handle);
            return handle;
        }

        public PlatformNativeHandles ResolveNativeSurface(
            Sdl3WindowOperations operations,
            nint windowHandle
        ) => failSurface
             ? throw new InvalidOperationException("Injected surface inspection failure.")
             : m_inner.ResolveNativeSurface(operations, windowHandle);

        public bool GetInitialFocus(
            Sdl3WindowOperations operations,
            nint windowHandle
        ) => false;
    }
}
