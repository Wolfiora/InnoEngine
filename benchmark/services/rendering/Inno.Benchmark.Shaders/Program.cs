using System;
using System.Collections.Generic;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Shaders;

internal static class Program
{
    private static int Main(string[] args)
    {
        var probes = new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal)
        {
            ["shaders"] = ShaderBenchmarks.MeasureProbe,
            ["shader-entries"] = static report => ShaderBenchmarks.MeasureShaderCapacity(report, byteLimit: false),
            ["shader-bytes"] = static report => ShaderBenchmarks.MeasureShaderCapacity(report, byteLimit: true)
        };

        return new BenchmarkRunner(typeof(Program).Assembly).Run(args, probes);
    }
}
