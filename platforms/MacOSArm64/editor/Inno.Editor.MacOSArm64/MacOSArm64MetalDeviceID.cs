using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia.Rendering.Composition;

namespace Inno.Editor.MacOSArm64;

internal readonly record struct MacOSArm64MetalDeviceID(ulong value)
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";

    internal void RequireCompositorDevice(ICompositionGpuInterop interop)
    {
        // Avalonia exposes the Metal registry ID as a big-endian LUID to match MoltenVK.
        if (value == 0 || interop.DeviceLuid is not { Length: sizeof(ulong) } luid
            || BinaryPrimitives.ReadUInt64BigEndian(luid) != value
        ) {
            throw new NotSupportedException("The Metal producer and compositor must use the same verified GPU.");
        }
    }

    internal static MacOSArm64MetalDeviceID Read(nint device)
        => new(device == 0 ? 0 : SendUInt64(device, Select("registryID")));

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint Select([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern ulong SendUInt64(
        nint receiver,
        nint selector
    );
}
