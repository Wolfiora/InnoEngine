using System;
using System.Collections.Generic;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Plugins;

internal static class Program
{
    private static int Main(string[] args)
    {
        var probes = new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal)
        {
            ["plugins"] = PluginScanBenchmarks.MeasureProbe
        };

        return new BenchmarkRunner(typeof(Program).Assembly).Run(args, probes);
    }
}
