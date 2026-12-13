using System;
using System.Diagnostics;
using System.IO;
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
                fixture.compiler.CollectArtifacts([]);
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
}
