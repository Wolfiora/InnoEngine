using System;
using System.Collections.Generic;
using System.IO;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Reload;

internal static class Program
{
    private static int Main(string[] args)
    {
        string modules = Path.Combine(AppContext.BaseDirectory, "Modules");
        if (Environment.GetEnvironmentVariable(ReloadFixture.MODULE_DIRECTORY_VARIABLE) is null)
        {
            Environment.SetEnvironmentVariable(ReloadFixture.MODULE_DIRECTORY_VARIABLE, modules);
        }

        var probes = new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal)
        {
            ["reload"] = ReloadBenchmarks.MeasureProbe
        };

        return new BenchmarkRunner(typeof(Program).Assembly).Run(args, probes);
    }
}
