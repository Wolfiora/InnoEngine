using System;
using System.Collections.Generic;
using System.IO;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Reload;

internal sealed class Program
{
    private Program() {}

    private static int Main(string[] args)
    {
        string modules = Path.Combine(AppContext.BaseDirectory, "Modules");
        if (Environment.GetEnvironmentVariable(ReloadFixture.MODULE_DIRECTORY_VARIABLE) is null)
        {
            Environment.SetEnvironmentVariable(ReloadFixture.MODULE_DIRECTORY_VARIABLE, modules);
        }

        return BenchmarkRunner.Run(typeof(Program).Assembly, args, new Dictionary<string, Action<ProbeReport>>
        {
            ["reload"] = Probes.Reload
        });
    }
}
