using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Avalonia.Rendering.Composition;

namespace Inno.Editor.MacOSArm64;

internal static class MacOSArm64MetalDevice
{
    private const string OBJC = "/usr/lib/libobjc.A.dylib";

    internal static ulong GetRegistryID(nint device) => device == 0 ? 0 : SendUInt64(device, Select("registryID"));

    internal static void RequireCompositorDevice(
        ICompositionGpuInterop interop,
        ulong registryID
    ) {
        // Avalonia exposes the Metal registry ID as a big-endian LUID to match MoltenVK.
        if (registryID == 0 || interop.DeviceLuid is not { Length: sizeof(ulong) } luid
            || BinaryPrimitives.ReadUInt64BigEndian(luid) != registryID
        ) {
            throw new NotSupportedException("The Metal producer and compositor must use the same verified GPU.");
        }
    }

    [DllImport(OBJC, EntryPoint = "sel_registerName")]
    private static extern nint Select([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJC, EntryPoint = "objc_msgSend")]
    private static extern ulong SendUInt64(
        nint receiver,
        nint selector
    );
}
