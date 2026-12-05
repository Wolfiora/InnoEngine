using System;
using Xunit;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[Trait("ProcessIsolation", "Required")]
public sealed class BgfxProcessLifetimeTests
{
    [Fact]
    public void SingleThreadedRuntimeCannotRestartWithEitherThreadingPolicy()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(SingleThreadedRuntimeCannotRestartWithEitherThreadingPolicy)
        )) {
            return;
        }

        using (var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.noop,
            forceSingleThreaded = true
        })) {
            device.BeginFrame();
            device.EndFrame();
        }
        foreach (bool inline in new[] { false, true })
        {
            Assert.Throws<InvalidOperationException>(() => new BgfxDevice(new BgfxDeviceOptions
            {
                preferredBackend = GraphicsApi.noop,
                forceSingleThreaded = inline
            }));
        }
    }

    [Fact]
    public void RejectedRendererWithoutASurfaceDoesNotChangeNativeThreadingMode()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(RejectedRendererWithoutASurfaceDoesNotChangeNativeThreadingMode)
        )) {
            return;
        }

        foreach (GraphicsApi? renderer in new GraphicsApi?[] { null, new GraphicsApi("fixture.unsupported") })
        {
            Assert.Throws<NotSupportedException>(() => new BgfxDevice(new BgfxDeviceOptions
            {
                preferredBackend = renderer,
                forceSingleThreaded = true
            }));
        }
        using var device = new BgfxDevice(new BgfxDeviceOptions { preferredBackend = GraphicsApi.noop });
        device.BeginFrame();
        device.EndFrame();
    }
}
