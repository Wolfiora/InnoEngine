using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Inno.Core.Execution;
using Inno.Core.Input;
using Inno.Core.Jobs;
using Inno.Editor.Application;
using Inno.Editor.Avalonia;
using Inno.Editor.Core;
using Inno.Scripting.Reload;
using Inno.Scripting.Reload.Integration.Tests;

namespace Inno.Benchmark.Scripting;

internal sealed class ScriptBenchmark : IDisposable
{
    private readonly DirectoryInfo m_directory = Directory.CreateTempSubdirectory("InnoScriptBenchmark");

    /// <inheritdoc/>
    public void Dispose() => m_directory.Delete(recursive: true);

    internal void MeasureScene(
        int objects,
        int iterations
    ) => new SceneSyncProbe(objects, iterations).Run(m_directory.FullName);

    internal void Run(
        bool packages,
        int samples
    ) {
        Console.WriteLine(JsonSerializer.Serialize(new { pid = Environment.ProcessId, packages, samples }));
        using IDisposable entry = JobResourceManager.instance.EnterEntry();
        using var resources = new LifetimeScope();
        using EditorProductSession product = EditorProductSession.Open(CreateOptions(), resources);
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

    private EditorHostOptions CreateOptions()
    {
        string directory = m_directory.FullName;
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
                owner.resources.Own(
                    new ScriptAuthoringSession(directory, typeof(ScriptBenchmark).Assembly.Location, owner.workerBudget)
                )
            ],
            executionWorker = new EditorExecutionWorkerLaunch(
                ScriptExecutionTestHost.buildID,
                static path => ScriptExecutionTestHost.CreateLaunch("--load-closure", path)
            )
        };
    }
}
