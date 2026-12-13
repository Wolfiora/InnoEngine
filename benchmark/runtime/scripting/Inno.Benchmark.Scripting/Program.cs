using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Jobs;
using Inno.Editor.Application;
using Inno.Editor.Avalonia;
using Inno.Editor.Core;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Inno.Scripting.Reload.Integration.Tests;

namespace Inno.Benchmark.Scripting;

internal sealed class Program
{
    private void Run(
        bool packages,
        int samples
    ) {
        string directory = Directory.CreateTempSubdirectory("InnoScriptBenchmark").FullName;
        Console.WriteLine(JsonSerializer.Serialize(new { pid = Environment.ProcessId, packages, samples }));
        try
        {
            using IDisposable entry = JobResourceManager.instance.EnterEntry();
            using var resources = new LifetimeScope();
            using EditorProductSession product = EditorProductSession.Open(CreateOptions(directory), resources);
            using IDisposable scope = product.EnterExecutionScope();
            var fixture = new ScriptFixture(product.project, packages);
            fixture.Prepare();
            fixture.Compile(samples);
            if (samples > 0)
            {
                fixture.Begin("enter");
                var play = new PlayProbe(product, fixture);
                play.Run(samples);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private EditorHostOptions CreateOptions(string directory)
    {
        string host = Path.Combine(
            Path.GetFullPath("../../..", RuntimeEnvironment.GetRuntimeDirectory()),
            OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
        );
        return new EditorHostOptions
        {
            projectDirectory = directory,
            dotnetHost = host,
            presentationCompiler = new AvaloniaScriptPresentationCompiler(host),
            keyboard = new EditorKeyboardPolicy(KeyModifier.Control, "Super"),
            createEngineHost = ScriptExecutionTestHost.CreateHost,
            deferReloadsToFrameBoundary = true,
            composeServices = owner =>
            [
                owner.resources.Own(new ScriptAuthoringSession(directory, typeof(Program).Assembly.Location, owner.workerBudget))
            ],
            executionWorker = new EditorExecutionWorkerLaunch(
                ScriptExecutionTestHost.buildID,
                static path => ScriptExecutionTestHost.CreateLaunch("--load-closure", path)
            )
        };
    }

    private static int Main(string[] arguments)
    {
        if (arguments is ["--script-compiler", string directory])
        {
            var worker = new ScriptCompilerWorker(directory, static host => new AvaloniaScriptPresentationCompiler(host));
            worker.RunAsync().GetAwaiter().GetResult();
            return 0;
        }
        if (arguments is [("plain" or "packages") and string fixture, string count])
        {
            int samples = int.Parse(count, CultureInfo.InvariantCulture);
            ArgumentOutOfRangeException.ThrowIfNegative(samples);
            var program = new Program();
            program.Run(fixture == "packages", samples);
            return 0;
        }
        return ScriptExecutionTestHost.Main(arguments);
    }
}
