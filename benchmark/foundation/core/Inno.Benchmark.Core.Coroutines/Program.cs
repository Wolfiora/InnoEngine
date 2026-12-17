using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Core.Coroutines;

internal static class Program
{
    private static int Main(string[] args) => new BenchmarkRunner(typeof(Program).Assembly).Run(args);
}
