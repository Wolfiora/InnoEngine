using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Scripting.Compiler.Tests;

public sealed class ResidentCompilerTests
{
    [Fact]
    public void WarmCompilerSurvivesSavesAndDiagnosticsAndRestartsAfterExit()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.compiler.Prewarm();
        fixture.Write("Probe.cs", "public class Probe { public int Value => 1; }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        int process = Assert.IsType<int>(fixture.compiler.processID);
        Assert.NotEqual(Environment.ProcessId, process);
        Assert.Equal(first.outputDirectory, fixture.Compile().outputDirectory);
        Assert.Equal(process, fixture.compiler.processID);
        fixture.Write("Probe.cs", "public class Probe { public int Value => 2; }");
        ScriptCompilationResult edit = fixture.Compile();
        Assert.True(edit.success);
        Assert.NotEqual(first.outputDirectory, edit.outputDirectory);
        fixture.compiler.GenerateProjectFiles(edit);
        Assert.True(File.Exists(Path.Combine(fixture.projectRoot, "InnoProject.sln")));
        Assert.Equal(process, fixture.compiler.processID);
        fixture.Write("Probe.cs", "public class Probe {");
        Assert.False(fixture.Compile().success);
        Assert.Equal(process, fixture.compiler.processID);
        using Process worker = Process.GetProcessById(process);
        worker.Kill();
        Assert.True(worker.WaitForExit(10_000));
        Assert.True(SpinWait.SpinUntil(() => fixture.compiler.processID is null, 10_000));
        fixture.Write("Probe.cs", "public class Probe { public int Value => 3; }");
        Assert.True(fixture.Compile().success);
        Assert.NotEqual(process, Assert.IsType<int>(fixture.compiler.processID));
    }

    [Fact]
    public async Task RuntimeSelectionBindsTargetAndRejectsAnImageChangedAfterCapture()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.Write("Probe.cs", "public class Probe { }");
        fixture.Rescan();
        string directory = Directory.CreateDirectory(Path.Combine(fixture.projectRoot, "Target")).FullName;
        foreach (string path in Directory.EnumerateFiles(AppContext.BaseDirectory, "Inno.*.dll"))
        {
            File.Copy(path, Path.Combine(directory, Path.GetFileName(path)));
        }
        var first = new ScriptRuntimeDeploymentInputs(directory, directory, "osx-arm64");
        var second = new ScriptRuntimeDeploymentInputs(directory, directory, "win-x64");
        ScriptCompilationResult mac = await fixture.compiler.CompileRuntimeDeploymentAsync(first);
        Assert.True(mac.success, string.Join(Environment.NewLine, mac.diagnostics));
        int process = Assert.IsType<int>(fixture.compiler.processID);
        ScriptCompilationResult windows = await fixture.compiler.CompileRuntimeDeploymentAsync(second);
        Assert.True(windows.success, string.Join(Environment.NewLine, windows.diagnostics));
        Assert.NotEqual(mac.outputDirectory, windows.outputDirectory);
        var change = new ReplaceImage(Path.Combine(directory, "Inno.Scene.dll"));
        ScriptCompilationResult rejected = await fixture.compiler.CompileRuntimeDeploymentAsync(first, change);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, diagnostic => diagnostic.message.Contains("changed after capture", StringComparison.Ordinal));
        Assert.Equal(process, fixture.compiler.processID);
    }

    [Fact]
    public void WorkerReparsesSourcesAboveTheSyntaxBudgetWithoutRetiringTheProcess()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.Write("Large.cs", "//" + new string('x', 8 * 1024 * 1024) + "\npublic class Large { }");
        fixture.Write("Caller.cs", "public class Caller { public int Value => 1; }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        int process = Assert.IsType<int>(fixture.compiler.processID);
        fixture.Write("Caller.cs", "public class Caller { public int Value => 2; }");
        ScriptCompilationResult second = fixture.Compile();
        Assert.True(second.success, string.Join(Environment.NewLine, second.diagnostics));
        Assert.Equal(2, second.stageTimings.Count(timing => timing.stage.StartsWith("Parsing ", StringComparison.Ordinal)));
        Assert.Equal(process, fixture.compiler.processID);
    }

    [Fact]
    public void LeasedGenerationSurvivesCollectionUntilAllReadersRetire()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Probe.cs", "public class Probe { }");
        ScriptCompilationResult result = fixture.Compile();
        using (IDisposable first = result.AcquireLease())
        {
            using (IDisposable second = result.AcquireLease())
            {
                Directory.SetLastWriteTimeUtc(result.outputDirectory!, DateTime.UtcNow.AddDays(-10));
                string root = Path.GetDirectoryName(result.outputDirectory!)!;
                for (int index = 0; index < 1_025; index++)
                {
                    Directory.CreateDirectory(Path.Combine(root, index.ToString("X3").PadRight(64, '0')));
                }
                Assert.True(fixture.compiler.CollectArtifacts([]) > 0);
                Assert.True(Directory.Exists(result.outputDirectory));
            }
            fixture.compiler.CollectArtifacts([]);
            Assert.True(Directory.Exists(result.outputDirectory));
        }
        fixture.compiler.CollectArtifacts([]);
        Assert.False(Directory.Exists(result.outputDirectory));
    }

    [Fact]
    public async Task PrivateChannelBoundsAdmissionAndDiscardsCancelledWorkers()
    {
        using var client = new ScriptRoleClient(
            ScriptWorkerRole.Authoring,
            Path.GetTempPath(),
            Guid.NewGuid(),
            typeof(CompilerTestHost).Assembly.Location
        );
        var payload = new byte[5 * 1024 * 1024 + 3];
        payload[^1] = 37;
        Assert.Equal(payload, await client.RequestAsync(5, payload));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.RequestAsync(4, [1]));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.RequestAsync(6, new byte[64 * 1024 * 1024 + 1]));
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> running = client.RequestAsync(6, [], cancellation.Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.RequestAsync(7, [1]));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.Null(client.processID);
        Assert.Equal(new byte[] { 7 }, await client.RequestAsync(7, [7]));
    }

    private sealed class ReplaceImage(string path) : IProgress<ScriptCompilationProgress>
    {
        /// <summary>
        /// Changes a valid PE image between selection and worker validation.
        /// </summary>
        /// <param name="value">
        /// The stage reported by the Compiler host.
        /// </param>
        public void Report(ScriptCompilationProgress value)
        {
            if (value.stage == "Compiling captured script inputs...")
            {
                using var output = new FileStream(path, FileMode.Append);
                output.WriteByte(1);
            }
        }
    }
}
