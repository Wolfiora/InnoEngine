using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Inno.Adapter.Presentation;
using Inno.Editor.Avalonia;

namespace Inno.Editor.WindowsX64;

internal sealed class WindowsX64GameSurface : AvaloniaWorkerOutput
{
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private nint m_handle;
    private uint m_threadID;
    private (Guid sessionID, long generation) m_identity;

    /// <inheritdoc/>
    public override bool TryPresent(
        Window window,
        PresentationViewportAttachment attachment,
        AvaloniaViewportComposition? composition
    ) {
        nint parent = window.TryGetPlatformHandle()?.Handle ?? 0;
        (Guid sessionID, long generation) identity = (attachment.output.sessionID, attachment.workerGeneration);
        bool replacing = identity != m_identity;
        nint next = replacing
                    ? FindWindowEx(-3, 0, "STATIC", $"InnoGame-{identity.sessionID:N}-{identity.generation}")
                    : m_handle;
        uint threadID = GetWindowThreadProcessId(next, out _);
        if (replacing && threadID == 0)
        {
            return false;
        }
        if (parent == 0 || threadID == 0 || !replacing && threadID != m_threadID)
        {
            throw new InvalidOperationException("The worker's Game View window is unavailable.");
        }
        nint previous = replacing ? -3 : GetParent(next);
        if (previous != parent)
        {
            Reparent(next, parent);
        }
        try
        {
            if (!SetWindowPos(
                next,
                0,
                Pixels(attachment.origin.X),
                Pixels(attachment.origin.Y),
                Pixels(attachment.size.X),
                Pixels(attachment.size.Y),
                SWP_NOACTIVATE | SWP_SHOWWINDOW
            )) {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            if (replacing && next != m_handle)
            {
                Detach();
            }
        }
        catch
        {
            if (previous != parent && GetWindowThreadProcessId(next, out _) == threadID)
            {
                if (replacing)
                {
                    ShowWindow(next, 0);
                }
                Reparent(next, previous);
            }
            throw;
        }
        m_handle = next;
        m_threadID = threadID;
        m_identity = identity;
        return true;

        int Pixels(float value) => checked((int)Math.Round(value * attachment.scale));
    }

    /// <inheritdoc/>
    public override void Detach()
    {
        // The retiring worker can exit before its successor is installed.
        // An HWND recycled by another owner must never be parked with it.
        if (m_handle != 0 && GetWindowThreadProcessId(m_handle, out _) == m_threadID)
        {
            ShowWindow(m_handle, 0);
            if (GetWindowThreadProcessId(m_handle, out _) == m_threadID)
            {
                Reparent(m_handle, -3);
            }
        }
        m_handle = 0;
        m_threadID = 0;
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
    private static extern uint GetWindowThreadProcessId(
        nint handle,
        out uint processID
    );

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
