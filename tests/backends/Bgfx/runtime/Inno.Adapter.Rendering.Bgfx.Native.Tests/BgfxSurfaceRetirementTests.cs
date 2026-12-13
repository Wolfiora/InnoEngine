using System;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Platform;
using Inno.Rendering;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[Collection("Windowed BGFX")]
[Trait("ProcessIsolation", "Required")]
public sealed class BgfxSurfaceRetirementTests
{
    [Fact]
    public void MultiThreadedSurfaceAcknowledgesDestructionAfterTheFollowingSubmission()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxSurfaceRetirementTests) + "." + nameof(MultiThreadedSurfaceAcknowledgesDestructionAfterTheFollowingSubmission)
        )) {
            return;
        }
        VerifyRetirement(false);
    }

    [Fact]
    public void InlineSurfaceUsesTheSameConservativeAcknowledgment()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxSurfaceRetirementTests) + "." + nameof(InlineSurfaceUsesTheSameConservativeAcknowledgment)
        )) {
            return;
        }
        VerifyRetirement(true);
    }

    [Fact]
    public void InvalidIntegrationFailsBeforeTakingTheProcessOwner()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxSurfaceRetirementTests) + "." + nameof(InvalidIntegrationFailsBeforeTakingTheProcessOwner)
        )) {
            return;
        }

        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Invalid integration",
            width = 100,
            height = 90,
            visible = false
        });
        Assert.Throws<ArgumentException>(() => new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = OperatingSystem.IsWindows()
                               ? new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
                               : new GraphicsApi(GraphicsApi.METAL_ID),
            window = window,
            surfaceIntegration = new InvalidIntegration()
        }));
        using var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = OperatingSystem.IsWindows()
                               ? new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
                               : new GraphicsApi(GraphicsApi.METAL_ID),
            window = window,
            surfaceIntegration = new FixtureIntegration()
        });
        device.BeginFrame();
        device.EndFrame();
    }

    private static void VerifyRetirement(bool inline)
    {
        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow primary = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Primary surface",
            width = 100,
            height = 90,
            visible = false
        });
        using Sdl3PlatformWindow additional = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Additional surface",
            width = 100,
            height = 90,
            visible = false
        });
        var integration = new FixtureIntegration();
        using var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = OperatingSystem.IsWindows()
                               ? new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
                               : new GraphicsApi(GraphicsApi.METAL_ID),
            window = primary,
            surfaceIntegration = integration,
            forceSingleThreaded = inline,
            deferredDestroyFrames = 100
        });
        PlatformNativeHandles native = additional.nativeHandles;
        var handles = new PlatformNativeHandles(
            native.windowHandle,
            native.displayHandle,
            new PlatformNativeHandleID("fixture.custom-surface")
        );
        RenderSurfaceHandle surface = device.CreateWindowSurface(handles, 100, 90, "Custom surface");
        device.ResizeWindowSurface(surface, 110, 95);
        device.ResizeWindowSurface(surface, 120, 100);
        Task retirement = device.RetireWindowSurfaceAsync(surface);
        Assert.False(retirement.IsCompleted);
        Assert.Equal(2, integration.resolveCount);
        Assert.Throws<ArgumentException>(() => device.ResizeWindowSurface(surface, 120, 100));

        device.BeginFrame();
        Assert.Throws<InvalidOperationException>(() => device.DrainWindowSurfaceRetirements());
        device.EndFrame();
        Assert.False(retirement.IsCompleted);
        device.BeginFrame();
        device.EndFrame();
        Assert.True(retirement.IsCompletedSuccessfully);
        Assert.False(additional.isClosed);

        // Exceed the native frame-credit count without relying on another product frame to flush it.
        for (int cycle = 0; cycle < 8; cycle++)
        {
            RenderSurfaceHandle final = device.CreateWindowSurface(handles, 100, 90, "Drained surface");
            Task drained = device.RetireWindowSurfaceAsync(final);
            device.DrainWindowSurfaceRetirements();
            Assert.True(drained.IsCompletedSuccessfully);
            Assert.False(primary.isClosed);
            Assert.False(additional.isClosed);
        }
        device.DrainWindowSurfaceRetirements();
        device.BeginFrame();
        device.EndFrame();
    }

    private sealed class FixtureIntegration : IBgfxSurfaceIntegration
    {
        internal int resolveCount;
        public bool supportsAdditionalSurfaces => true;

        public BgfxSurfaceDescriptor Resolve(
            PlatformNativeHandles handles,
            BgfxSurfaceRole role
        ) {
            resolveCount++;
            return new BgfxSurfaceDescriptor(handles.windowHandle, handles.displayHandle, true);
        }
    }

    private sealed class InvalidIntegration : IBgfxSurfaceIntegration
    {
        public bool supportsAdditionalSurfaces => true;

        public BgfxSurfaceDescriptor Resolve(
            PlatformNativeHandles handles,
            BgfxSurfaceRole role
        ) => default;
    }
}
