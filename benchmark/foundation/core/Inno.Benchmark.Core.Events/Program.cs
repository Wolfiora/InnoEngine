using Inno.Benchmark.Runner;

namespace Inno.Benchmark.Core.Events;

internal static class Program
{
    private static int Main(string[] args) => new BenchmarkRunner(typeof(Program).Assembly).Run(args);
}
