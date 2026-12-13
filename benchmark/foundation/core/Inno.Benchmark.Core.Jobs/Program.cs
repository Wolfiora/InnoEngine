using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Core.Jobs;

internal sealed class Program
{
    private Program() {}

    private static int Main(string[] args) => BenchmarkRunner.Run(typeof(Program).Assembly, args);
}
