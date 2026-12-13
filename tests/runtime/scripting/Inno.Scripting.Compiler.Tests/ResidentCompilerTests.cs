using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Jobs;

namespace Inno.Scripting.Compiler.Tests;

public sealed class ResidentCompilerTests
{
    /// <summary>
    /// Checks that a warm worker emits the same artifacts and warnings as a fresh serial compiler after a save.
    /// </summary>
    /// <returns>
    /// Completion after both compilers emit from the same project snapshot.
    /// </returns>
    [Fact]
    public async Task ResidentBodyEditMatchesIndependentInProcessEmit()
    {
        using var fixture = new CompilerFixture(resident: true);
        fixture.Write("Caller.cs", "#warning Caller\npublic class Caller { public int Read() => new Probe().Value; }");
        fixture.Write("Probe.cs", "#warning Probe\npublic class Probe { public int Value => 1; }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));

        // Force a fresh emit of downstream assemblies too. A warm hit would embed the original dependency MVID.
        string cache = Path.GetDirectoryName(first.outputDirectory!)!;
        Directory.Move(cache, Path.Combine(fixture.projectRoot, "InitialArtifacts"));
        fixture.Write("Probe.cs", "#warning Probe\npublic class Probe { public int Value => 2; }");
        ScriptCompilationResult edited = fixture.Compile();
        fixture.compiler.Dispose();
        Assert.True(edited.success, string.Join(Environment.NewLine, edited.diagnostics));
        foreach (string file in new[] { "Inno.GameScripts.dll", "Inno.GameScripts.pdb" })
        {
            Assert.NotEqual(first.artifactFingerprints[file], edited.artifactFingerprints[file]);
        }

        // Remove both assembly and generation hits so the second compiler must emit from the same committed sources.
        Directory.Move(cache, Path.Combine(fixture.projectRoot, "ResidentArtifacts"));
        using ScriptCompiler independent = fixture.CreateCompiler(resident: false);
        ScriptCompilationResult rebuilt = await independent.CompileAuthoringGenerationAsync();

        Assert.True(rebuilt.success, string.Join(Environment.NewLine, rebuilt.diagnostics));
        Assert.Contains("Inno.GameScripts", rebuilt.compiledAssemblyNames);
        Assert.Equal(2, edited.diagnostics.Count(static diagnostic => diagnostic.id == "CS1030"));
        Assert.Equal(rebuilt.diagnostics, edited.diagnostics);
        Assert.Equal(rebuilt.artifactFingerprints, edited.artifactFingerprints);
    }

    [Fact]
    public async Task ResidentWorkerResizesBetweenRequestsAndYieldsComputeWhileIdle()
    {
        JobResourceManager jobs = JobResourceManager.instance;
        JobComputeStatistics original = jobs.GetComputeStatistics();
        try
        {
            jobs.ConfigureCompute(jobs.maximumComputeCapacity, isPlaying: false);
            using var fixture = new CompilerFixture(resident: true);
            fixture.Write("Probe.cs", "public class Probe {}");
            ScriptCompilationResult first = fixture.Compile();
            Assert.True(first.success);
            int initial = Assert.IsType<int>(fixture.compiler.processID);
            JobComputeRoleStatistics idle = Compiler();
            Assert.Equal(0, idle.inUse);
            Assert.True(idle.peak >= idle.capacity);
            jobs.ConfigureCompute(1, isPlaying: true);
            await jobs.RunIOAsync(() => fixture.compiler.GenerateProjectFilesAsync(first)).WaitAsync(TimeSpan.FromSeconds(30));
            int resized = Assert.IsType<int>(fixture.compiler.processID);
            Assert.Equal(idle.capacity > 1, resized != initial);
            Assert.Equal(1, Compiler().capacity);
            Assert.Equal(0, Compiler().inUse);
            Assert.Equal(0, Compiler().queued);
        }
        finally
        {
            jobs.ConfigureCompute(original.capacity, original.isPlaying);
        }

        JobComputeRoleStatistics Compiler() => jobs.GetComputeStatistics().roles.Single(static role => role.role == "Compiler");
    }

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
    public async Task WorkerReportsAnInconsistentManifestBeforeResolvingReferences()
    {
        using var fixture = new CompilerFixture();
        using var client = new ScriptRoleClient(
            ScriptWorkerRole.Compiler,
            fixture.projectRoot,
            Guid.NewGuid(),
            typeof(CompilerTestHost).Assembly.Location
        );
        byte[] request = """
            {
              "operation": 1,
              "capture": "00:00:00",
              "manifest": {
                "sdk": "10.0.402", "configuration": "", "symbols": [],
                "references": ["unresolved.dll"], "hashes": ["unresolved"],
                "target": "mismatched-target", "deployment": null, "runtimeFiles": null,
                "presentation": null, "host": null,
                "sources": {
                  "gameSources": [], "editorSources": [], "definitions": [], "assemblies": [], "includesEditor": true
                }
              }
            }
            """u8.ToArray();
        byte[] response = await client.RequestAsync(1, request);
        using JsonDocument reply = JsonDocument.Parse(response);
        Assert.False(reply.RootElement.GetProperty("success").GetBoolean());
        JsonElement diagnostic = Assert.Single(reply.RootElement.GetProperty("diagnostics").EnumerateArray());
        Assert.Contains("mismatched-target", diagnostic.GetProperty("message").GetString(), StringComparison.Ordinal);
        int worker = Assert.IsType<int>(client.processID);

        string invalidReference = Encoding.UTF8.GetString(request)
            .Replace("mismatched-target", RuntimeInformation.RuntimeIdentifier, StringComparison.Ordinal);
        byte[] rejected = await client.RequestAsync(2, Encoding.UTF8.GetBytes(invalidReference));
        using JsonDocument second = JsonDocument.Parse(rejected);
        Assert.False(second.RootElement.GetProperty("success").GetBoolean());
        JsonElement invalid = Assert.Single(second.RootElement.GetProperty("diagnostics").EnumerateArray());
        Assert.Contains("absolute paths", invalid.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(worker, client.processID);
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
        Assert.Equal(RuntimeInformation.RuntimeIdentifier, new ScriptRuntimeDeploymentInputs(directory, directory).runtimeIdentifier);
        Assert.Throws<ArgumentException>(() => new ScriptRuntimeDeploymentInputs(directory, directory, " "));
        var first = new ScriptRuntimeDeploymentInputs(directory, directory, "osx-arm64");
        var second = new ScriptRuntimeDeploymentInputs(directory, directory, "win-x64");
        ScriptCompilationResult mac = await fixture.compiler.CompileRuntimeDeploymentAsync(first);
        Assert.True(mac.success, string.Join(Environment.NewLine, mac.diagnostics));
        int process = Assert.IsType<int>(fixture.compiler.processID);
        ScriptCompilationResult windows = await fixture.compiler.CompileRuntimeDeploymentAsync(second);
        Assert.True(windows.success, string.Join(Environment.NewLine, windows.diagnostics));
        Assert.NotEqual(mac.outputDirectory, windows.outputDirectory);
        string scene = Path.Combine(directory, "Inno.Scene.dll");
        var change = new ReplaceImage(scene);
        ScriptCompilationResult rejected = await fixture.compiler.CompileRuntimeDeploymentAsync(first, change);
        Assert.False(rejected.success);
        Assert.Contains(rejected.diagnostics, diagnostic => diagnostic.message.Contains("changed after capture", StringComparison.Ordinal));

        File.WriteAllBytes(scene, [0, 1, 2]);
        ScriptCompilationResult corrupt = await fixture.compiler.CompileRuntimeDeploymentAsync(first);
        Assert.False(corrupt.success);
        Assert.Contains(corrupt.diagnostics, static diagnostic => (
            diagnostic.id == "INNO2012" && diagnostic.message.Contains("Inno.Scene.dll", StringComparison.Ordinal)
        ));

        File.Delete(scene);
        ScriptCompilationResult incomplete = await fixture.compiler.CompileRuntimeDeploymentAsync(first);
        Assert.False(incomplete.success);
        Assert.Contains(incomplete.diagnostics, static diagnostic =>
            diagnostic.message.Contains("missing runtime assembly 'Inno.Scene'", StringComparison.Ordinal));

        File.Copy(Path.Combine(AppContext.BaseDirectory, "Inno.Scene.dll"), scene);
        ScriptCompilationResult restored = await fixture.compiler.CompileRuntimeDeploymentAsync(first);
        Assert.True(restored.success, string.Join(Environment.NewLine, restored.diagnostics));
        Assert.Equal(mac.outputDirectory, restored.outputDirectory);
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
    public void PublicationRejectsFullLeasedBucketsAndRetriesAfterReadersRetire()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Probe.cs", "public class Probe { public int Value => 1; }");
        ScriptCompilationResult first = fixture.Compile();
        Assert.True(first.success, string.Join(Environment.NewLine, first.diagnostics));
        string generation = first.outputDirectory!;
        string root = Path.GetDirectoryName(generation)!;
        string prefix = Path.GetFileName(generation)[..3];
        string assembly = Path.Combine(generation, "Inno.GameScripts.dll");
        byte[] original = File.ReadAllBytes(assembly);
        DateTime stamp = DateTime.UtcNow.AddHours(-1);
        using (first.AcquireLease())
        {
            for (int index = 0; index < 1_023; index++)
            {
                string path = Path.Combine(root, prefix + index.ToString("X61"));
                Directory.CreateDirectory(path);
                Directory.SetLastWriteTimeUtc(path, stamp);
            }
            fixture.Write("Probe.cs", "public class Probe { public int Value => 2; }");
            IOException failure = Assert.Throws<IOException>(() => fixture.Compile());
            Assert.Contains("insufficient idle capacity", failure.Message, StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllBytes(assembly));
            Assert.True(Directory.Exists(Path.Combine(root, prefix + 0.ToString("X61"))));
        }

        ScriptCompilationResult retry = fixture.Compile();
        Assert.True(retry.success, string.Join(Environment.NewLine, retry.diagnostics));
        Assert.NotEqual(generation, retry.outputDirectory);
        Assert.False(Directory.Exists(Path.Combine(root, prefix + 0.ToString("X61"))));
        Assert.True(Directory.Exists(Path.Combine(root, prefix + 1_022.ToString("X61"))));
        Assert.Equal(0, fixture.compiler.CollectArtifacts([]));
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

    [Fact]
    public async Task ConcurrentDisposalSharesExitWithTheInterruptedExchange()
    {
        await using var client = new ScriptRoleClient(
            ScriptWorkerRole.Authoring,
            Path.GetTempPath(),
            Guid.NewGuid(),
            typeof(CompilerTestHost).Assembly.Location
        );
        Assert.Equal(new byte[] { 1 }, await client.RequestAsync(1, [1]));
        using Process process = Process.GetProcessById(client.processID!.Value);
        using var cancellation = new CancellationTokenSource();
        Task<byte[]> running = client.RequestAsync(2, [], cancellation.Token);
        Assert.False(running.IsCompleted);

        cancellation.Cancel();
        Task first = client.DisposeAsync().AsTask();
        Task second = client.DisposeAsync().AsTask();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15));

        Assert.True(process.HasExited);
        Assert.Null(client.processID);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.RequestAsync(3, [3]));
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
