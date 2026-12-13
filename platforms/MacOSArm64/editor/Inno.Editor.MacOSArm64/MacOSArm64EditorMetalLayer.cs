using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Inno.Adapter.Platform;

namespace Inno.Editor.MacOSArm64;

internal sealed class MacOSArm64EditorMetalLayer : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string OBJECTIVE_C = "/usr/lib/libobjc.A.dylib";
    private const string QUARTZ_CORE = "/System/Library/Frameworks/QuartzCore.framework/QuartzCore";

    private readonly PlatformNativeHandleID m_handleKind = new(PlatformNativeHandleID.COCOA);

    internal MacOSArm64EditorMetalLayer()
        : base(ownsHandle: true)
    {
        // The renderer owns a separate layer. Avalonia retains control of the window's layer tree.
        nint framework = NativeLibrary.Load(QUARTZ_CORE);
        try
        {
            nint allocation = Send(GetClass("CAMetalLayer"), GetSelector("alloc"));
            nint layer = Send(allocation, GetSelector("init"));
            if (layer == 0)
            {
                throw new InvalidOperationException("Could not create the Editor's Metal rendering layer.");
            }
            SetHandle(layer);
        }
        finally
        {
            NativeLibrary.Free(framework);
        }
    }

    internal PlatformNativeHandles nativeHandles
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);

            return new PlatformNativeHandles(handle, handleKind: m_handleKind);
        }
    }

    /// <inheritdoc/>
    protected override bool ReleaseHandle()
    {
        Release(handle, GetSelector("release"));
        return true;
    }

    [DllImport(OBJECTIVE_C, EntryPoint = "objc_getClass")]
    private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJECTIVE_C, EntryPoint = "sel_registerName")]
    private static extern nint GetSelector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(OBJECTIVE_C, EntryPoint = "objc_msgSend")]
    private static extern nint Send(
        nint receiver,
        nint selector
    );

    [DllImport(OBJECTIVE_C, EntryPoint = "objc_msgSend")]
    private static extern void Release(
        nint receiver,
        nint selector
    );
}
