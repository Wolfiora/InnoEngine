using System;
using System.Collections.Generic;
using System.IO;
using Inno.Benchmark.Runner;
using Inno.Native.LibraryLoading;

namespace Inno.Benchmark.MiniAudio;

internal static class Program
{
    private static int Main(string[] args)
    {
        var probes = new Dictionary<string, Action<ProbeReport>>(StringComparer.Ordinal)
        {
            ["processor-buffer"] = OfflineAudioBenchmarks.MeasureProbe
        };

        return new BenchmarkRunner(typeof(Program).Assembly).Run(args, probes, Available);
    }

    private static bool Available()
    {
        try
        {
            var loader = new NativeDllLoader();
            _ = loader.FindNativeLibrary("miniaudio-release");
            return true;
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine("Unavailable: " + exception.Message);
            return false;
        }
    }
}
