using System;
using Xunit;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Core.Execution;
using Inno.Integration.MacOSArm64.Bgfx.Runtime;
using Inno.Rendering;

namespace Inno.Adapter.Rendering.Bgfx.Native.Tests;

[Trait("ProcessIsolation", "Required")]
public sealed class BgfxProcessLifetimeTests
{
    [Fact]
    public void MacOSWindowlessMetalInfersBackendFromFactoryAndReleasesTheSuppliedDevice()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(MacOSWindowlessMetalInfersBackendFromFactoryAndReleasesTheSuppliedDevice)
        )) {
            return;
        }
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        MacOSArm64WindowlessMetalDevice? hardware = null;
        using (var device = new BgfxDevice(new BgfxDeviceOptions
        {
            createWindowlessDevice = () => hardware = MacOSArm64WindowlessMetalDevice.Create()
        })) {
            Assert.Equal(GraphicsApi.metal, device.capabilities.backend);
            device.BeginFrame();
            device.EndFrame();
        }

        Assert.Equal(0, hardware!.nativeDevice);
    }

    [Fact]
    public void MacOSWindowlessMetalCancellationWaitsForNativeReadbackRetirement()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(MacOSWindowlessMetalCancellationWaitsForNativeReadbackRetirement)
        )) {
            return;
        }
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.metal,
            createWindowlessDevice = static () => MacOSArm64WindowlessMetalDevice.Create()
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
    public void PostInitializationFailureRetainsAndRetriesWindowlessDeviceCleanup()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(PostInitializationFailureRetainsAndRetriesWindowlessDeviceCleanup)
        )) {
            return;
        }
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        MacOSArm64WindowlessMetalDevice? hardware = null;
        RetryableWindowlessDevice? retained = null;
        AggregateException failure = Assert.Throws<AggregateException>(() => new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.metal,
            requiredAdapterVendor = ushort.MaxValue,
            createWindowlessDevice = () => retained = new RetryableWindowlessDevice(
                hardware = MacOSArm64WindowlessMetalDevice.Create()
            )
        }));

        Assert.NotNull(retained);
        Assert.Contains(failure.Flatten().InnerExceptions, static exception => exception is NotSupportedException);
        Assert.Contains(failure.Flatten().InnerExceptions, static exception => exception is RetirementPendingException);
        Assert.Equal(1, retained!.disposeAttempts);

        using (var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.metal,
            createWindowlessDevice = static () => MacOSArm64WindowlessMetalDevice.Create()
        })) {
            Assert.Equal(GraphicsApi.metal, device.capabilities.backend);
        }

        Assert.Equal(2, retained.disposeAttempts);
        Assert.Equal(0, hardware!.nativeDevice);
    }

    [Fact]
    public void PreInitializationFailureRetainsFactoryDeviceUntilLeaseRetry()
    {
        if (NativeWindowTestHost.RunIfRequired(
            nameof(BgfxProcessLifetimeTests) + "." + nameof(PreInitializationFailureRetainsFactoryDeviceUntilLeaseRetry)
        )) {
            return;
        }
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        MacOSArm64WindowlessMetalDevice? hardware = null;
        RetryableWindowlessDevice? retained = null;
        AggregateException failure = Assert.Throws<AggregateException>(() => new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.noop,
            createWindowlessDevice = () => retained = new RetryableWindowlessDevice(
                hardware = MacOSArm64WindowlessMetalDevice.Create()
            )
        }));

        Assert.NotNull(retained);
        Assert.Contains(failure.Flatten().InnerExceptions, static exception => exception is ArgumentException);
        Assert.Contains(failure.Flatten().InnerExceptions, static exception => exception is RetirementPendingException);
        Assert.Equal(1, retained!.disposeAttempts);

        using (var device = new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.metal,
            createWindowlessDevice = static () => MacOSArm64WindowlessMetalDevice.Create()
        })) {
            Assert.Equal(GraphicsApi.metal, device.capabilities.backend);
        }

        Assert.Equal(2, retained.disposeAttempts);
        Assert.Equal(0, hardware!.nativeDevice);
    }

    [Fact]
    public void WindowlessDirect3D11RequiresAnExplicitHardwareDevice()
    {
        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = GraphicsApi.direct3D11
        }));

        Assert.Contains("explicitly selected hardware device", exception.Message);
    }

    [Fact]
    public void SingleThreadedRuntimeCannotRestartWithEitherThreadingPolicy()
    {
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
    public void UnsupportedRendererIsRejectedBeforeTheNativeThreadingModeChanges()
    {
        Assert.Throws<NotSupportedException>(() => new BgfxDevice(new BgfxDeviceOptions
        {
            preferredBackend = new GraphicsApi("fixture.unsupported"),
            forceSingleThreaded = true
        }));
        using var device = new BgfxDevice(new BgfxDeviceOptions { preferredBackend = GraphicsApi.noop });
        device.BeginFrame();
        device.EndFrame();
    }

    private sealed class RetryableWindowlessDevice(MacOSArm64WindowlessMetalDevice owner) : IBgfxWindowlessDevice
    {
        public int disposeAttempts { get; private set; }

        public GraphicsApi backend => owner.backend;

        public ushort vendorID => owner.vendorID;

        public nint nativeDevice => owner.nativeDevice;

        public void Dispose()
        {
            disposeAttempts++;
            if (disposeAttempts == 1)
            {
                throw new InvalidOperationException("injected post-initialization cleanup failure");
            }
            owner.Dispose();
        }
    }
}
