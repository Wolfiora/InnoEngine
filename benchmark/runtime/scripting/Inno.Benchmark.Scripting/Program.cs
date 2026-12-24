using System;
using System.Globalization;
using Inno.Editor.Avalonia;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload.Integration.Tests;

namespace Inno.Benchmark.Scripting;

internal static class Program
{
    private static int Main(string[] arguments)
    {
        if (arguments is ["--script-compiler", string directory])
        {
            var worker = new ScriptCompilerWorker(directory, static host => new AvaloniaScriptPresentationCompiler(host));
            worker.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        if (arguments is ["scene-sync", string objects, string iterations])
        {
            using var owner = new ScriptBenchmark();
            owner.MeasureScene(int.Parse(objects, CultureInfo.InvariantCulture), int.Parse(iterations, CultureInfo.InvariantCulture));
            return 0;
        }
        if (arguments is [("plain" or "packages") and string fixture, string count])
        {
            int samples = int.Parse(count, CultureInfo.InvariantCulture);
            ArgumentOutOfRangeException.ThrowIfNegative(samples);
            using var benchmark = new ScriptBenchmark();
            benchmark.Run(fixture == "packages", samples);
            return 0;
        }
        return ScriptExecutionTestHost.Main(arguments);
    }
}
