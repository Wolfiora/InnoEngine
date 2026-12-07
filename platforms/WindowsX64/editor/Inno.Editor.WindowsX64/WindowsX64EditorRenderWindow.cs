using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Inno.Adapter.Platform;

namespace Inno.Editor.WindowsX64;

internal sealed partial class WindowsX64EditorRenderWindow : IDisposable
{
    private const uint C_WS_POPUP = 0x8000_0000;
    private nint m_handle;

    private WindowsX64EditorRenderWindow(nint handle)
    {
        m_handle = handle;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_handle != 0)
        {
            if (!DestroyWindow(m_handle))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            m_handle = 0;
        }
    }

    internal static (PlatformNativeHandles handles, IDisposable owner) Create()
    {
        // The Avalonia compositor owns the visible HWND and its swapchain.
        nint handle = CreateWindowEx(0, "STATIC", null, C_WS_POPUP, 0, 0, 1, 1, 0, 0, 0, 0);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        return (
            new PlatformNativeHandles(handle, handleKind: PlatformNativeHandleID.win32),
            new WindowsX64EditorRenderWindow(handle)
        );
    }

    [LibraryImport("user32.dll", EntryPoint = "CreateWindowExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateWindowEx(
        uint extendedStyle,
        string className,
        string? windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        nint parent,
        nint menu,
        nint instance,
        nint parameter
    );

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);
}
