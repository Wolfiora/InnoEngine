using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Inno.Adapter.Platform;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64EditorMetalLayer : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string C_OBJECTIVE_C = "/usr/lib/libobjc.A.dylib";
    private const string C_QUARTZ_CORE = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    private MacOSArm64EditorMetalLayer(nint layer)
        : base(ownsHandle: true)
    {
        SetHandle(layer);
    }

    /// <inheritdoc/>
    protected override bool ReleaseHandle()
    {
        Release(handle, GetSelector("release"));
        return true;
    }

    internal static (PlatformNativeHandles handles, IDisposable owner) Create()
    {
        // The renderer owns a separate layer. Avalonia retains control of the window's layer tree.
        nint framework = NativeLibrary.Load(C_QUARTZ_CORE);
        try
        {
            nint allocation = Send(GetClass("CAMetalLayer"), GetSelector("alloc"));
            nint layer = Send(allocation, GetSelector("init"));
            if (layer == 0)
            {
                throw new InvalidOperationException("Could not create the Editor's Metal rendering layer.");
            }
            return (new PlatformNativeHandles(layer, handleKind: PlatformNativeHandleID.cocoa), new MacOSArm64EditorMetalLayer(layer));
        }
        finally
        {
            NativeLibrary.Free(framework);
        }
    }

    [DllImport(C_OBJECTIVE_C, EntryPoint = "objc_getClass")]
    private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(C_OBJECTIVE_C, EntryPoint = "sel_registerName")]
    private static extern nint GetSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(C_OBJECTIVE_C, EntryPoint = "objc_msgSend")]
    private static extern nint Send(
        nint receiver,
        nint selector
    );

    [DllImport(C_OBJECTIVE_C, EntryPoint = "objc_msgSend")]
    private static extern void Release(
        nint receiver,
        nint selector
    );
}
