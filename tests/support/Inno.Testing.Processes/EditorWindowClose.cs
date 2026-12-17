using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace Inno.Testing.Processes;

/// <summary>
/// Requests a normal close of an Editor window for an owned test process.
/// </summary>
public sealed class EditorWindowClose
{
    private readonly Process m_editor;
    private readonly List<nint> m_windows = [];
    private ExceptionDispatchInfo? m_failure;

    private EditorWindowClose(Process editor)
    {
        m_editor = editor;
    }

    /// <summary>
    /// Requests close using the host's window system without terminating the process.
    /// </summary>
    /// <param name="editor">
    /// The Editor process started by the fixture.
    /// </param>
    /// <returns>
    /// Whether the window system accepted a close request.
    /// </returns>
    public static async Task<bool> RequestAsync(Process editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        if (editor.HasExited)
        {
            return false;
        }
        var request = new EditorWindowClose(editor);
        if (OperatingSystem.IsWindows())
        {
            return request.RequestWindowsClose();
        }
        if (!OperatingSystem.IsMacOS())
        {
            throw new PlatformNotSupportedException("The host has no Editor quit transport.");
        }

        return await request.RequestMacCloseAsync();
    }

    private async Task<bool> RequestMacCloseAsync()
    {
        const string QUIT = """
            use framework "AppKit"
            on run arguments
                set ownedApplication to current application's NSRunningApplication's runningApplicationWithProcessIdentifier:((item 1 of arguments) as integer)
                if ownedApplication is missing value then error "Editor process missing"
                if not ((ownedApplication's terminate()) as boolean) then error "Editor refused quit"
            end run
            """;
        var start = new ProcessStartInfo("/usr/bin/osascript")
        {
            UseShellExecute = false,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-e");
        start.ArgumentList.Add(QUIT);
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(m_editor.Id.ToString(CultureInfo.InvariantCulture));
        using Process close = Process.Start(start) ?? throw new IOException("Cannot start the Editor quit transport.");
        Task<string> errors = close.StandardError.ReadToEndAsync();
        try
        {
            await close.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (close.ExitCode != 0)
            {
                if (m_editor.HasExited)
                {
                    return false;
                }
                throw new IOException($"Editor quit transport exited with {close.ExitCode}: {(await errors).Trim()}");
            }
            return true;
        }
        finally
        {
            NativeProcessTestHost.TerminateIfRunning(close);
            await errors;
        }
    }

    private bool CaptureWindow(
        nint window,
        nint state
    ) {
        try
        {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner == (uint)m_editor.Id)
            {
                var title = new StringBuilder(256);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString() == "InnoEngine Editor")
                {
                    m_windows.Add(window);
                }
            }
            return true;
        }
        catch (Exception failure)
        {
            m_failure = ExceptionDispatchInfo.Capture(failure);
            return false;
        }
    }

    private bool RequestWindowsClose()
    {
        if (!EnumWindows(CaptureWindow, nint.Zero))
        {
            m_failure?.Throw();
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (m_windows.Count == 0)
        {
            return false;
        }
        if (m_windows.Count != 1)
        {
            throw new InvalidOperationException("The owned Editor has an ambiguous primary window.");
        }
        GetWindowThreadProcessId(m_windows[0], out uint currentOwner);
        if (currentOwner != (uint)m_editor.Id)
        {
            throw new InvalidOperationException("The Editor window ownership changed before close.");
        }
        if (!PostMessage(m_windows[0], 0x0010, nint.Zero, nint.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        return true;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(
        WindowCallback callback,
        nint state
    );

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(
        nint window,
        out uint process
    );

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetWindowText(
        nint window,
        StringBuilder text,
        int maximum
    );

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool PostMessage(
        nint window,
        uint message,
        nint first,
        nint second
    );

    private delegate bool WindowCallback(
        nint window,
        nint state
    );
}
