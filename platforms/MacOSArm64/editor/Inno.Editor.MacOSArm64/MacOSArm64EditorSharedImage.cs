using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Editor.Avalonia;
using Inno.Rendering;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64EditorSharedImage : AvaloniaSharedImage
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";
    private const string IOSURFACE = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    private const string CORE_FOUNDATION = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    private readonly BgfxDevice m_device;
    private readonly nint m_surface;
    private readonly nint m_nativeTexture;
    private readonly nint m_produced;
    private readonly nint m_consumed;
    private ICompositionImportedGpuImage? m_import;
    private ICompositionImportedGpuSemaphore? m_producedImport;
    private ICompositionImportedGpuSemaphore? m_consumedImport;
    private ulong m_sequence;

    internal MacOSArm64EditorSharedImage(
        BgfxDevice device,
        RenderTextureDescriptor source
    ) {
        if (device.capabilities.backend != new GraphicsApi(GraphicsApi.METAL_ID)
            || source.dimension != RenderTextureDimension.Texture2D
            || source.format is not (RenderTextureFormat.RGBA8 or RenderTextureFormat.RGBA8Srgb)
        ) {
            throw new NotSupportedException("Avalonia shared viewports on macOS require a Metal RGBA8 texture.");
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
            m_produced = Send(nativeDevice, GetSelector("newSharedEvent"));
            m_consumed = Send(nativeDevice, GetSelector("newSharedEvent"));
            if (m_surface == 0 || m_nativeTexture == 0 || m_produced == 0 || m_consumed == 0)
            {
                throw new InvalidOperationException("Metal could not allocate a shared Editor image.");
            }
            this.texture = device.ImportExternalTexture(descriptor, "Avalonia IOSurface", m_nativeTexture);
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

    /// <inheritdoc/>
    public override PersistentTextureHandle texture { get; }

    /// <inheritdoc/>
    public override RenderTextureDescriptor descriptor { get; }

    /// <inheritdoc/>
    public override Task PresentAsync(
        ICompositionGpuInterop interop,
        CompositionDrawingSurface surface
    ) {
        m_import ??= interop.ImportImage(
            new PlatformHandle(m_surface, KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef),
            new PlatformGraphicsExternalImageProperties
            {
                Width = descriptor.width,
                Height = descriptor.height,
                Format = PlatformGraphicsExternalImageFormat.R8G8B8A8UNorm,
                TopLeftOrigin = true
            }
        );
        m_producedImport ??= interop.ImportSemaphore(
            new PlatformHandle(m_produced, KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent)
        );
        m_consumedImport ??= interop.ImportSemaphore(
            new PlatformHandle(m_consumed, KnownPlatformGraphicsExternalSemaphoreHandleTypes.MetalSharedEvent)
        );
        ulong sequence = checked(++m_sequence);
        SendUInt(m_produced, GetSelector("setSignaledValue:"), checked((nuint)sequence));
        return surface.UpdateWithTimelineSemaphoresAsync(m_import, m_producedImport, sequence, m_consumedImport, sequence);
    }

    /// <inheritdoc/>
    public override Task RetireAsync(Task presentation)
    {
        Task renderRetirement = m_device.DestroyExternalTextureAsync(texture);
        return ReleaseImportAsync(renderRetirement, presentation);
    }

    internal nint surface => m_surface;

    private async Task ReleaseImportAsync(
        Task renderRetirement,
        Task presentation
    ) {
        await renderRetirement;
        try
        {
            try
            {
                await presentation;
            }
            finally
            {
                if (m_consumedImport is not null)
                {
                    await m_consumedImport.DisposeAsync();
                }
                if (m_producedImport is not null)
                {
                    await m_producedImport.DisposeAsync();
                }
                if (m_import is not null)
                {
                    await m_import.DisposeAsync();
                }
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
        SendVoid(m_consumed, release);
        SendVoid(m_produced, release);
        SendVoid(m_nativeTexture, release);
        if (m_surface != 0)
        {
            ReleaseCoreFoundation(m_surface);
        }
    }

    private unsafe nint CreateSurface(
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
