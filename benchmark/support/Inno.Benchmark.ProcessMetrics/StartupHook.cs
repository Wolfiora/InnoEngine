using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

// The .NET startup hook protocol requires this name in the global namespace.
internal sealed class StartupHook
{
    private readonly string m_report;
    private readonly long m_allocated;
    private readonly int m_gen0;
    private readonly int m_gen1;
    private readonly int m_gen2;

    private StartupHook(string report)
    {
        m_report = report;
        m_allocated = GC.GetTotalAllocatedBytes(true);
        m_gen0 = GC.CollectionCount(0);
        m_gen1 = GC.CollectionCount(1);
        m_gen2 = GC.CollectionCount(2);
    }

    public static void Initialize()
    {
        const string REPORT_VARIABLE = "INNO_BENCHMARK_PROCESS_METRICS";
        string? report = Environment.GetEnvironmentVariable(REPORT_VARIABLE);
        if (string.IsNullOrEmpty(report)) return;

        // Only the measured process may capture this report, not its children.
        Environment.SetEnvironmentVariable(REPORT_VARIABLE, null);
        var hook = new StartupHook(report);
        AppDomain.CurrentDomain.ProcessExit += hook.WriteMetrics;
    }

    private void WriteMetrics(
        object? sender,
        EventArgs args
    ) {
        long bytes = GC.GetTotalAllocatedBytes(true) - m_allocated;
        AppDomain.CurrentDomain.ProcessExit -= WriteMetrics;
        using Process process = Process.GetCurrentProcess();
        File.WriteAllLines(m_report, [
            "pid=" + Environment.ProcessId,
            "runtime=" + Environment.Version,
            "allocatedBytes=" + bytes,
            "gen0=" + (GC.CollectionCount(0) - m_gen0),
            "gen1=" + (GC.CollectionCount(1) - m_gen1),
            "gen2=" + (GC.CollectionCount(2) - m_gen2),
            "cpuMilliseconds=" + process.TotalProcessorTime.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)
        ]);
    }
}
