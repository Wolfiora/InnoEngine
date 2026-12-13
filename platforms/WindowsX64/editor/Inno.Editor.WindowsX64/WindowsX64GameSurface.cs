using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64GameSurface : AvaloniaGameSurface
{
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private nint m_handle;
    private (Guid sessionID, long generation) m_identity;

    /// <inheritdoc/>
    public override void Present(
        Window window,
        PresentationViewportAttachment attachment
    ) {
        nint parent = window.TryGetPlatformHandle()?.Handle ?? 0;
        (Guid sessionID, long generation) identity = (attachment.sessionID, attachment.generation);
        string name = $"InnoGame-{identity.sessionID:N}-{identity.generation}";
        nint next = identity == m_identity ? m_handle : FindWindowEx(-3, 0, "STATIC", name);
        if (parent == 0 || !IsWindow(next))
        {
            throw new InvalidOperationException("The worker's Game View window is unavailable.");
        }
        nint previous = GetParent(next);
        if (previous != parent)
        {
            Reparent(next, parent);
        }
        if (!SetWindowPos(
            next,
            0,
            Pixels(attachment.origin.X),
            Pixels(attachment.origin.Y),
            Pixels(attachment.size.X),
            Pixels(attachment.size.Y),
            SWP_NOACTIVATE | SWP_SHOWWINDOW
        )) {
            int error = Marshal.GetLastPInvokeError();
            Reparent(next, previous);
            throw new Win32Exception(error);
        }
        if (next != m_handle)
        {
            Detach();
            m_handle = next;
            m_identity = identity;
        }

        int Pixels(float value) => checked((int)Math.Round(value * attachment.scale));
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        if (m_handle != 0 && IsWindow(m_handle))
        {
            ShowWindow(m_handle, 0);
            Reparent(m_handle, -3);
        }
        m_handle = 0;
        m_identity = default;
    }

    /// <inheritdoc/>
    public override void Dispose() => Detach();

    private void Reparent(
        nint child,
        nint parent
    ) {
        if (SetParent(child, parent) == 0 && Marshal.GetLastPInvokeError() != 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(
        nint parent,
        nint previous,
        string className,
        string name
    );

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetParent(nint handle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetParent(
        nint child,
        nint parent
    );

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(
        nint handle,
        int command
    );

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint handle,
        nint after,
        int x,
        int y,
        int width,
        int height,
        uint flags
    );
}
