using System;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using Xunit;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[Trait("ProcessIsolation", "Required")]
public sealed class BgfxProcessLifetimeTests
{
    [Fact]
    public void IsolatedAdapterCannotAcquireTheNativeProcessRuntime()
    {
        var isolated = new AssemblyLoadContext("Isolated BGFX adapter", isCollectible: true);
        try
        {
            Assembly adapter = isolated.LoadFromAssemblyPath(typeof(BgfxDevice).Assembly.Location);
            Type deviceType = adapter.GetType(typeof(BgfxDevice).FullName!, throwOnError: true)!;
            object options = adapter.CreateInstance(typeof(BgfxDeviceOptions).FullName!)!;
            var backend = new GraphicsApi(GraphicsApi.NOOP_ID);
            options.GetType().GetProperty(nameof(BgfxDeviceOptions.preferredBackend))!.SetValue(options, backend);

            TargetInvocationException failure = Assert.Throws<TargetInvocationException>(
                () => Activator.CreateInstance(deviceType, options)
            );
            InvalidOperationException rejected = Assert.IsType<InvalidOperationException>(failure.InnerException);
            Assert.Contains("default load context", rejected.Message, StringComparison.Ordinal);
        }
        finally
        {
            isolated.Unload();
        }
    }

    [Fact]
    public void RetiredDeviceCannotReleaseOrUseItsSuccessor()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(RetiredDeviceCannotReleaseOrUseItsSuccessor)
        )) {
            return;
        }

        var options = new BgfxDeviceOptions { preferredBackend = new GraphicsApi(GraphicsApi.NOOP_ID) };
        using var first = new BgfxDevice(options);
        uint generation = first.generation;
        Assert.Throws<InvalidOperationException>(() => new BgfxDevice(options));
        first.BeginFrame();
        var descriptor = new RenderTextureDescriptor(4, 4, RenderTextureFormat.RGBA8, RenderTextureUsage.Sampled);
        PersistentTextureHandle texture = first.CreateTexture(descriptor, "Previous generation");
        first.EndFrame();
        first.Dispose();

        using var successor = new BgfxDevice(options);
        Assert.NotEqual(generation, successor.generation);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.BeginFrame());
        Assert.Throws<InvalidOperationException>(() => new BgfxDevice(options));
        successor.BeginFrame();
        Assert.Throws<ArgumentException>(() => successor.DestroyTexture(texture));
        successor.EndFrame();
    }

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
            preferredBackend = new GraphicsApi(GraphicsApi.NOOP_ID),
            forceSingleThreaded = true
        })) {
            device.BeginFrame();
            device.EndFrame();
        }
        foreach (bool inline in new[] { false, true })
        {
            Assert.Throws<InvalidOperationException>(() => new BgfxDevice(new BgfxDeviceOptions
            {
                preferredBackend = new GraphicsApi(GraphicsApi.NOOP_ID),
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
        using var device = new BgfxDevice(new BgfxDeviceOptions { preferredBackend = new GraphicsApi(GraphicsApi.NOOP_ID) });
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
            preferredBackend = new GraphicsApi(GraphicsApi.METAL_ID),
            forceSingleThreaded = true
        });
        Assert.Equal(new GraphicsApi(GraphicsApi.METAL_ID), device.capabilities.backend);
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
