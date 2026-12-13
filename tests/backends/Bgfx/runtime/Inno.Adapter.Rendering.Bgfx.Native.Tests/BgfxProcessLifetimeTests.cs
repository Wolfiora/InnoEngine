using System;
using System.Runtime.Versioning;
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

    [Fact]
    [SupportedOSPlatform("macos")]
    public void ExplicitWindowlessMetalClearsAndReadsAnOffscreenTexture()
    {
        if (!OperatingSystem.IsMacOS() || NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(ExplicitWindowlessMetalClearsAndReadsAnOffscreenTexture)
        )) {
            return;
        }
        using var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.metal,
            forceSingleThreaded = true
        });
        Assert.Equal(GraphicsApi.metal, device.capabilities.backend);
        Assert.Null(device.primaryPresentationSize);

        var readbackDescriptor = new RenderTextureDescriptor(
            4,
            4,
            RenderTextureFormat.RGBA8,
            RenderTextureUsage.CopyDestination | RenderTextureUsage.Readback
        );
        device.BeginFrame();
        PersistentTextureHandle texture = device.CreateTexture(readbackDescriptor, "Windowless readback");
        var builder = new RenderGraphBuilder(1, device.capabilities);
        RenderTextureHandle output = builder.CreateTexture(
            "Windowless color",
            new RenderTextureDescriptor(4, 4, RenderTextureFormat.RGBA8, RenderTextureUsage.ColorAttachment | RenderTextureUsage.CopySource)
        );
        RenderTextureHandle readbackTarget = builder.ImportTexture("Windowless readback", texture, readbackDescriptor);
        var phase = new RenderPhaseID("tests.windowless");
        builder
            .AddRasterPass("Windowless clear", phase, 0, static (
                _,
                _
            ) => {})
            .UseColorAttachment(output, 0, RenderLoadAction.Clear, clearColor: new RenderClearColor(1f, 0f, 1f, 1f))
            .HasSideEffect();
        builder
            .AddCopyPass(
                "Windowless copy",
                phase,
                (source: output, destination: readbackTarget),
                static (
                    textures,
                    pass
                ) => pass.commands.CopyTexture(textures.source, textures.destination)
            )
            .CopyTexture(output, readbackTarget)
            .HasSideEffect();
        RenderGraphCompileResult result = builder.Compile();
        Assert.True(result.succeeded, string.Join(Environment.NewLine, result.diagnostics));
        Assert.NotNull(result.graph);
        device.Execute(result.graph, 1);
        device.EndFrame();

        device.BeginFrame();
        RenderTextureReadbackHandle readback = device.BeginTextureReadback(texture);
        device.EndFrame();
        RenderTextureReadbackResult? pixels = null;
        for (int frame = 0; frame < 8 && pixels is null; frame++)
        {
            device.BeginFrame();
            _ = device.TryGetTextureReadback(readback, out pixels);
            device.EndFrame();
        }

        Assert.NotNull(pixels);
        Assert.Equal((byte[])[255, 0, 255, 255], pixels.data.Span[..4].ToArray());
    }
}
