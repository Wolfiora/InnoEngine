using System;
using System.Runtime.InteropServices;

namespace Inno.Platform.WindowsX64;

/// <summary>
/// Requests millisecond timer resolution for a Windows frame loop.
/// </summary>
/// <remarks>
/// The dispatcher and isolated workers each own a request in their own process.
/// Resolution is advisory. Callers must still check elapsed time after waking.
/// Dispose on the owning thread when the loop exits.
/// </remarks>
public sealed partial class WindowsX64FrameTiming : IDisposable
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
