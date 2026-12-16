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
        if (ReadCompositor(interop) != this)
        {
            throw new NotSupportedException("The Metal producer and compositor must use the same verified GPU.");
        }
    }

    internal static MacOSArm64MetalDeviceID ReadCompositor(ICompositionGpuInterop interop)
    {
        // Avalonia exposes the Metal registry ID as a big-endian LUID to match MoltenVK.
        ulong id = interop.DeviceLuid is { Length: sizeof(ulong) } luid ? BinaryPrimitives.ReadUInt64BigEndian(luid) : 0;
        return id != 0
               ? new MacOSArm64MetalDeviceID(id)
               : throw new NotSupportedException("The compositor did not identify its Metal GPU.");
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
