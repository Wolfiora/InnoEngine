using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Rendering;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64SharedTexture
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string IOSURFACE = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    private const string CORE_FOUNDATION = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private readonly BgfxDevice m_device;
    private readonly nint m_surface;
    private readonly nint m_nativeTexture;

    internal MacOSArm64SharedTexture(
        BgfxDevice device,
        RenderTextureDescriptor source
    ) {
        if (device.capabilities.backend != GraphicsApi.metal
            || source.dimension != RenderTextureDimension.Texture2D
            || source.format is not (RenderTextureFormat.RGBA8 or RenderTextureFormat.RGBA8Srgb)
        ) {
            throw new NotSupportedException("Shared viewports on macOS require a Metal RGBA8 texture.");
        }
        m_device = device;
        this.descriptor = new RenderTextureDescriptor(source.width, source.height, source.format, RenderTextureUsage.CopyDestination);
        nint nativeDevice = device.BorrowNativeContext();
        nint pool = Send(GetClass("NSAutoreleasePool"), GetSelector("new"));
        try
        {
            m_surface = CreateSurface(source.width, source.height);
            nuint format = source.format == RenderTextureFormat.RGBA8Srgb ? 71u : 70u;
            nint nativeDescriptor = TextureDescriptor(
                GetClass("MTLTextureDescriptor"),
                GetSelector("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                format,
                (nuint)source.width,
                (nuint)source.height,
                0
            );
            SendUInt(nativeDescriptor, GetSelector("setStorageMode:"), 0);
            m_nativeTexture = CreateMetalTexture(
                nativeDevice,
                GetSelector("newTextureWithDescriptor:iosurface:plane:"),
                nativeDescriptor,
                m_surface,
                0
            );
            if (m_surface == 0 || m_nativeTexture == 0)
            {
                throw new InvalidOperationException("Metal could not allocate a shared Editor image.");
            }
            this.texture = device.ImportExternalTexture(descriptor, "Shared IOSurface", m_nativeTexture);
        }
        catch
        {
            ReleaseNative();
            throw;
        }
        finally
        {
            SendVoid(pool, GetSelector("drain"));
        }
    }

    internal PersistentTextureHandle texture { get; }

    internal RenderTextureDescriptor descriptor { get; }

    internal nint surface => m_surface;

    internal Task RetireProducerAsync() => RetireAsync(null);

    internal Task RetireWithCompositorAsync(
        Task consumer,
        Func<Task> releaseImports
    ) => RetireAsync(() => ReleaseConsumerAsync(consumer, releaseImports));

    private async Task RetireAsync(Func<Task>? releaseConsumer)
    {
        await m_device.DestroyExternalTextureAsync(texture);
        try
        {
            if (releaseConsumer is not null)
            {
                await releaseConsumer();
            }
        }
        finally
        {
            ReleaseNative();
        }
    }

    private void ReleaseNative()
    {
        nint release = GetSelector("release");
        SendVoid(m_nativeTexture, release);
        if (m_surface != 0)
        {
            ReleaseCoreFoundation(m_surface);
        }
    }

    private static async Task ReleaseConsumerAsync(
        Task consumer,
        Func<Task> releaseImports
    ) {
        try
        {
            await consumer;
        }
        finally
        {
            await releaseImports();
        }
    }

    private static unsafe nint CreateSurface(
        int width,
        int height
    ) {
        nint framework = NativeLibrary.Load(IOSURFACE);
        try
        {
            nint* keys = stackalloc nint[]
            {
                SurfaceKey("kIOSurfaceWidth"),
                SurfaceKey("kIOSurfaceHeight"),
                SurfaceKey("kIOSurfaceBytesPerElement"),
                SurfaceKey("kIOSurfacePixelFormat")
            };
            nint number = GetClass("NSNumber");
            nint createNumber = GetSelector("numberWithUnsignedLongLong:");
            nint* values = stackalloc nint[]
            {
                Number(number, createNumber, (ulong)width),
                Number(number, createNumber, (ulong)height),
                Number(number, createNumber, 4),
                Number(number, createNumber, 0x5247_4241)
            };
            nint dictionary = Dictionary(
                GetClass("NSDictionary"),
                GetSelector("dictionaryWithObjects:forKeys:count:"),
                values,
                keys,
                4
            );
            return CreateIOSurface(dictionary);
        }
        finally
        {
            NativeLibrary.Free(framework);
        }

        nint SurfaceKey(string name) => Marshal.ReadIntPtr(NativeLibrary.GetExport(framework, name));
    }

    [DllImport(IOSURFACE, EntryPoint = "IOSurfaceCreate")]
    private static extern nint CreateIOSurface(nint dictionary);

    [DllImport(CORE_FOUNDATION, EntryPoint = "CFRelease")]
    private static extern void ReleaseCoreFoundation(nint value);

    [DllImport(OBJC, EntryPoint = "objc_getClass")]
    private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint GetSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint Send(
        nint receiver,
        nint selector
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(
        nint receiver,
        nint selector
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern void SendUInt(
        nint receiver,
        nint selector,
        nuint value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint Number(
        nint receiver,
        nint selector,
        ulong value
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern unsafe nint Dictionary(
        nint receiver,
        nint selector,
        nint* values,
        nint* keys,
        nuint count
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint TextureDescriptor(
        nint receiver,
        nint selector,
        nuint format,
        nuint width,
        nuint height,
        byte mipmapped
    );

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern nint CreateMetalTexture(
        nint receiver,
        nint selector,
        nint descriptor,
        nint surface,
        nuint plane
    );
}
