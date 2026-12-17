using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Inno.Benchmark.Product;

internal static class Program
{
    private static async Task<int> Main(string[] arguments)
    {
        string[] cases = ["editor", "player-short", "player-long", "game-cold", "game-warm", "support-pack"];
        try
        {
            if (arguments is [] or ["list"])
            {
                Console.WriteLine(string.Join(Environment.NewLine, cases));
                return 0;
            }
            if (!cases.Contains(arguments[0], StringComparer.Ordinal))
            {
                throw new ArgumentException($"Unknown product scenario: {arguments[0]}");
            }
            if (!(OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
            {
                Console.Error.WriteLine("Unavailable: product scenarios require a registered desktop host.");
                return 3;
            }
            var benchmark = new ProductBenchmark(arguments[0], ParseOptions(arguments));
            return await benchmark.RunAsync().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            Console.Error.WriteLine(failure.Message);
            return 1;
        }
    }

    private static IReadOnlyDictionary<string, string> ParseOptions(string[] arguments)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 1; index < arguments.Length; index += 2)
        {
            string key = arguments[index];
            if (index + 1 >= arguments.Length || key is not ("--executable" or "--project" or "--input-revision" or "--target"
                or "--tools-target" or "--support-packs" or "--startup-scene" or "--graphics-api" or "--hardware" or "--expected-artifact"
                or "--artifacts" or "--dotnet" or "--timeout-seconds" or "--metrics-hook") || !options.TryAdd(key, arguments[index + 1])
            ) {
                throw new ArgumentException($"Unknown, incomplete or duplicate option: {key}");
            }
        }
        return options;
    }
}
