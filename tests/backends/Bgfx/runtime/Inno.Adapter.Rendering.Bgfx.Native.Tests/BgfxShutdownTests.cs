using System;
using Xunit;
using Inno.Adapter.Platform;
using Inno.Adapter.Platform.Sdl3;
using Inno.Platform;
using Inno.Rendering;
using Inno.Testing.Sdl3;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[Collection("Windowed BGFX")]
[Trait("ProcessIsolation", "Required")]
public sealed class BgfxShutdownTests
{
    [Fact]
    public void CancellationWaitsForNativeReadbackRetirement()
    {
        if (NativeWindowTestHost.RunIfRequired(nameof(BgfxShutdownTests) + "." + nameof(CancellationWaitsForNativeReadbackRetirement)))
        {
            return;
        }

        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Readback retirement",
            width = 100,
            height = 90,
            visible = false
        });
        using var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = OperatingSystem.IsWindows()
                               ? new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
                               : new GraphicsApi(GraphicsApi.METAL_ID),
            window = window,
            surfaceIntegration = new FixtureIntegration()
        });
        Assert.True(device.capabilities.Supports(GraphicsCapability.TextureReadback));

        var descriptor = new RenderTextureDescriptor(4, 4, RenderTextureFormat.RGBA8, RenderTextureUsage.Readback);
        device.BeginFrame();
        PersistentTextureHandle texture = device.CreateTexture(descriptor, "Native Readback Cancellation");
        RenderTextureReadbackHandle readback = device.BeginTextureReadback(texture);
        Assert.False(device.CancelTextureReadback(readback));
        device.EndFrame();

        bool retired = false;
        for (int frame = 0; frame < 8 && !retired; frame++)
        {
            device.BeginFrame();
            retired = device.CancelTextureReadback(readback);
            device.EndFrame();
        }
        Assert.True(retired, "The BGFX readback remained pending after eight submitted frames.");
    }

    [Fact]
    public void ShutdownAfterAnOffscreenGraphReleasesTheProcessOwner()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxShutdownTests) + "." + nameof(ShutdownAfterAnOffscreenGraphReleasesTheProcessOwner)
        )) {
            return;
        }

        string? requestedBackend = Environment.GetEnvironmentVariable("INNO_TEST_GRAPHICS_API");
        GraphicsApi backend = requestedBackend is null
                              ? OperatingSystem.IsWindows()
                                ? new GraphicsApi(GraphicsApi.DIRECT3D11_ID)
                                : new GraphicsApi(GraphicsApi.METAL_ID)
                              : new GraphicsApi(requestedBackend);
        using var application = new Sdl3PlatformApplication(NativeHostFixture.Create());
        using Sdl3PlatformWindow window = application.CreateWindow(new PlatformWindowOptions
        {
            title = "Resource retirement",
            width = 100,
            height = 90,
            visible = false
        });
        var options = new BgfxDeviceOptions
        {
            preferredBackend = backend,
            window = window,
            surfaceIntegration = new FixtureIntegration()
        };

        using (var device = new BgfxDevice(options))
        {
            Assert.Equal(backend, device.capabilities.backend);
            var builder = new RenderGraphBuilder(1, device.capabilities);
            var descriptor = new RenderTextureDescriptor(
                32,
                32,
                RenderTextureFormat.RGBA8,
                RenderTextureUsage.ColorAttachment | RenderTextureUsage.Sampled
            );
            RenderTextureHandle target = builder.CreateTexture("Retired target", descriptor);
            builder
                .AddRasterPass("Offscreen clear", new RenderPhaseID("tests.shutdown"), 0, static (
                    _,
                    _
                ) => {})
                .UseColorAttachment(target, 0, RenderLoadAction.Clear)
                .HasSideEffect();
            RenderGraphCompileResult result = builder.Compile();
            Assert.NotNull(result.graph);

            device.BeginFrame();
            device.CreateTexture(descriptor, "Device-owned texture");
            device.Execute(result.graph!, 1);
            device.EndFrame();
            device.Dispose();
            Assert.Equal(0u, device.generation);
            Assert.False(window.isClosed);
        }

        // A completed shutdown must release the process lease while retaining the borrowed window.
        using var successor = new BgfxDevice(options);
        Assert.Equal(backend, successor.capabilities.backend);
    }

    private sealed class FixtureIntegration : IBgfxSurfaceIntegration
    {
        public bool supportsAdditionalSurfaces => true;

        public BgfxSurfaceDescriptor Resolve(
            PlatformNativeHandles handles,
            BgfxSurfaceRole role
        ) => new(handles.windowHandle, handles.displayHandle, true);
    }
}
