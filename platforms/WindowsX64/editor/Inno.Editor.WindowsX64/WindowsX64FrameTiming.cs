using System;
using System.Runtime.InteropServices;

namespace Inno.Editor.WindowsX64;

// Both the dispatcher and the execution worker use interruptible millisecond
// waits. Each process owns its own request and releases it with its frame loop.
internal sealed partial class WindowsX64FrameTiming : IDisposable
{
    private bool m_active = BeginPeriod(1) == 0;

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_active)
        {
            _ = EndPeriod(1);
            m_active = false;
        }
    }

    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static partial uint BeginPeriod(uint milliseconds);

    [LibraryImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static partial uint EndPeriod(uint milliseconds);
}
