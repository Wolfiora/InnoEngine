using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Inno.Adapter.Platform;

namespace Inno.Editor.WindowsX64;

internal sealed partial class WindowsX64EditorRenderWindow : IDisposable
{
    private const uint WS_POPUP = 0x8000_0000;
    private const uint WM_SIZE = 0x0005;
    private const nuint SIZE_MAXIMIZED = 2;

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

    internal static (PlatformNativeHandles handles, IDisposable owner) Create(Window window)
    {
        // The Avalonia compositor owns the visible HWND and its swapchain.
        nint handle = CreateWindowEx(0, "STATIC", null, WS_POPUP, 0, 0, 1, 1, 0, 0, 0, 0);
        if (handle == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        window.ScalingChanged += OnScalingChanged;
        return (
            new PlatformNativeHandles(handle, handleKind: PlatformNativeHandleID.win32),
            new WindowsX64EditorRenderWindow(handle)
        );
    }

    private static void OnScalingChanged(
        object? sender,
        EventArgs args
    ) {
        if (
            sender is not Window { WindowState: WindowState.Maximized } window
            || window.TryGetPlatformHandle() is not { } platform
            || !GetClientRect(platform.Handle, out ClientRect client)
        ) {
            return;
        }

        // Avalonia updates its scale before applying the suggested DPI rectangle. If the maximized
        // client keeps its pixel size, Windows sends no WM_SIZE to refresh the logical size.
        // Notify Avalonia before layout can write the stale scaled size into the restore bounds.
        nint size = (client.bottom << 16) | (client.right & 0xFFFF);
        SendMessage(platform.Handle, WM_SIZE, SIZE_MAXIMIZED, size);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetClientRect(
        nint window,
        out ClientRect rect
    );

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam
    );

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

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        /// <summary>
        /// Left edge of the client area at the client origin.
        /// </summary>
        public int left;

        /// <summary>
        /// Top edge of the client area at the client origin.
        /// </summary>
        public int top;

        /// <summary>
        /// Exclusive right edge, equal to the client width in pixels.
        /// </summary>
        public int right;

        /// <summary>
        /// Exclusive bottom edge, equal to the client height in pixels.
        /// </summary>
        public int bottom;
    }
}
