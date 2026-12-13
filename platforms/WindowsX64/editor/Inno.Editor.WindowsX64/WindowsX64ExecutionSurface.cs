using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Inno.Adapter.Platform;
using Inno.Adapter.Rendering.Bgfx;
using Inno.Core.Jobs;
using Inno.Editor.Avalonia;

using unsafe CreateQuery = delegate* unmanaged[Stdcall]<nint, ulong*, nint*, int>;
using unsafe EndQuery = delegate* unmanaged[Stdcall]<nint, nint, void>;
using unsafe GetImmediateContext = delegate* unmanaged[Stdcall]<nint, nint*, void>;
using unsafe GetQueryData = delegate* unmanaged[Stdcall]<nint, nint, nint, uint, uint, int>;

namespace Inno.Editor.WindowsX64;

// Keep the HWND responsive even when the worker is blocked on its execution channel.
internal sealed class WindowsX64ExecutionSurface : AvaloniaExecutionSurface
{
    private const uint WS_CHILD = 0x4000_0000;
    private const uint WS_DISABLED = 0x0800_0000;
    private const uint WS_EX_NOACTIVATE = 0x0800_0000;
    private const uint WM_QUIT = 0x0012;

    private readonly TaskCompletionSource<(nint handle, uint threadID)> m_created = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    private readonly DedicatedThreadLease m_thread;
    private readonly string m_name;
    private readonly nint m_handle;
    private readonly uint m_threadID;
    private nint m_nativeDevice;
    private bool m_first = true;
    private bool m_disposed;

    internal WindowsX64ExecutionSurface(
        Guid sessionID,
        long generation
    ) {
        m_name = $"InnoGame-{sessionID:N}-{generation}";
        m_thread = JobResourceManager.instance.StartThread("Game viewport", Pump);
        try
        {
            (m_handle, m_threadID) = m_created.Task.GetAwaiter().GetResult();
        }
        catch
        {
            m_thread.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public override PlatformNativeHandles nativeHandles
        => new(m_handle, handleKind: new PlatformNativeHandleID(PlatformNativeHandleID.WIN32));

    /// <inheritdoc/>
    public override void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        RequestClose();
        // Closing the host can destroy the child while GetMessage is still waiting.
        // Wake the owning queue independently of the child's lifetime.
        if (!m_thread.Join(TimeSpan.Zero) && !PostThreadMessage(m_threadID, WM_QUIT, 0, 0))
        {
            int error = Marshal.GetLastPInvokeError();
            if (!m_thread.Join(TimeSpan.Zero))
            {
                throw new Win32Exception(error);
            }
        }
        m_thread.Dispose();
        m_disposed = true;
    }

    /// <inheritdoc/>
    protected override void Resize(
        int width,
        int height
    ) {
        if (GetWindowThreadProcessId(m_handle, out _) != m_threadID)
        {
            throw new InvalidOperationException("The Game View's native child has closed.");
        }
        if (!SetWindowPos(m_handle, 0, 0, 0, width, height, 0x0016))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        m_first = true;
    }

    internal void Complete(BgfxDevice device)
    {
        if (m_first)
        {
            device.BeginFrame();
            try
            {
                m_nativeDevice = device.BorrowNativeContext();
            }
            finally
            {
                device.EndFrame();
            }
            m_first = false;
        }
        WaitForGpu(m_nativeDevice);
    }

    private unsafe void Pump()
    {
        try
        {
            // A message-only parent keeps candidates and parked surfaces off the desktop.
            nint handle = CreateWindowEx(WS_EX_NOACTIVATE, "STATIC", m_name, WS_CHILD | WS_DISABLED, 0, 0, 0, 0, -3, 0, 0, 0);
            if (handle == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            m_created.SetResult((handle, GetCurrentThreadId()));
            byte* message = stackalloc byte[48];
            while (true)
            {
                int status = GetMessage(message, 0, 0, 0);
                if (status < 0)
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }
                if (status == 0)
                {
                    break;
                }
                DispatchMessage(message);
            }
            if (GetWindowThreadProcessId(handle, out _) == GetCurrentThreadId() && !DestroyWindow(handle))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        catch (Exception failure)
        {
            if (!m_created.TrySetException(failure))
            {
                throw;
            }
        }
    }

    private unsafe void WaitForGpu(nint device)
    {
        // D3D11_QUERY_EVENT is signalled after all preceding immediate-context commands.
        const int CREATE_QUERY = 24;
        const int GET_IMMEDIATE_CONTEXT = 40;
        const int END = 28;
        const int GET_DATA = 29;
        nint context = 0;
        nint query = 0;
        ulong description = 0;
        nint* methods = *(nint**)device;
        CreateQuery create = (CreateQuery)methods[CREATE_QUERY];
        Marshal.ThrowExceptionForHR(create(device, &description, &query));
        try
        {
            GetImmediateContext getContext = (GetImmediateContext)methods[GET_IMMEDIATE_CONTEXT];
            getContext(device, &context);
            nint* commands = *(nint**)context;
            EndQuery end = (EndQuery)commands[END];
            GetQueryData getData = (GetQueryData)commands[GET_DATA];
            end(context, query);
            long start = Environment.TickCount64;
            int status;
            while ((status = getData(context, query, 0, 0, 0)) == 1)
            {
                if (Environment.TickCount64 - start > 5000)
                {
                    throw new TimeoutException("The Game View's Direct3D 11 submission did not complete.");
                }
                System.Threading.Thread.Yield();
            }
            Marshal.ThrowExceptionForHR(status);
        }
        finally
        {
            if (context != 0)
            {
                Marshal.Release(context);
            }
            Marshal.Release(query);
        }
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowEx(
        uint extendedStyle,
        string className,
        string title,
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

    [DllImport("user32.dll", EntryPoint = "GetMessageW", SetLastError = true)]
    private static extern unsafe int GetMessage(
        byte* message,
        nint handle,
        uint minimum,
        uint maximum
    );

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern unsafe nint DispatchMessage(byte* message);

    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW", SetLastError = true)]
    private static extern bool PostThreadMessage(
        uint threadID,
        uint message,
        nint first,
        nint second
    );

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(
        nint handle,
        out uint processID
    );

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyWindow(nint handle);
}
