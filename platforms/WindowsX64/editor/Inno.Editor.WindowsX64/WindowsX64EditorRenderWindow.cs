using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Inno.Adapter.Platform;

namespace Inno.Editor.WindowsX64;

internal sealed partial class WindowsX64EditorRenderWindow : IDisposable
{
    private const uint WS_POPUP = 0x8000_0000;
    private readonly PlatformNativeHandleID m_handleKind = new(PlatformNativeHandleID.WIN32);
    private nint m_handle;

    internal WindowsX64EditorRenderWindow()
    {
        // The Avalonia compositor owns the visible HWND and its swapchain.
        m_handle = CreateWindowEx(0, "STATIC", null, WS_POPUP, 0, 0, 1, 1, 0, 0, 0, 0);
        if (m_handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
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

    internal PlatformNativeHandles nativeHandles
    {
        get
        {
            ObjectDisposedException.ThrowIf(m_handle == 0, this);

            return new PlatformNativeHandles(m_handle, handleKind: m_handleKind);
        }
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
