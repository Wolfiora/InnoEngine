using System;
using System.Collections.Generic;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Assets;

internal static class Program
{
    private static int Main(string[] args)
    {
        var probes = new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal)
        {
            ["assets"] = AssetBenchmarks.MeasureProbe
        };

        return new BenchmarkRunner(typeof(Program).Assembly).Run(args, probes);
    }
}
