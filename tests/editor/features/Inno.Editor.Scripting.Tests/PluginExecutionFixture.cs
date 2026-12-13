using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Xunit;
using Inno.Extensibility.Modules;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

internal sealed class PluginExecutionFixture : IDisposable
{
    private readonly ScriptingFixture m_fixture;
    private readonly ScriptExecutionSupervisor m_supervisor;
    private readonly Guid m_sessionID = Guid.NewGuid();
    private ScriptExecutionIdentity? m_active;
    private long m_generation;
    private string m_scenario = "controller";

    internal PluginExecutionFixture(ScriptingFixture fixture)
    {
        m_fixture = fixture;
        m_supervisor = new ScriptExecutionSupervisor(typeof(PluginExecutionWorker).Module.ModuleVersionId, Launch, fixture.workerBudget);
    }

    public void Dispose()
    {
        m_supervisor.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (m_active is { } active)
        {
            AssertRetired(active);
        }
    }

    internal void Publish(
        ScriptCompilationResult compilation,
        string scenario = "controller"
    ) {
        m_scenario = scenario;
        ScriptExecutionIdentity next = Next();
        try
        {
            Stage(next, compilation);
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException(ReadFailure(next), failure);
        }

        Assert.NotEqual(Environment.ProcessId, ProcessID(next));
        Assert.True(m_supervisor.TryPublish(next, m_active));
        Assert.True(m_supervisor.HasAuthority(next));
        if (m_active is { } previous)
        {
            Assert.NotEqual(ProcessID(previous), ProcessID(next));
            Assert.True(m_supervisor.RetireInactiveAsync().AsTask().GetAwaiter().GetResult());
            AssertRetired(previous);
        }
        m_active = next;
        Advance();
    }

    internal void Reject(
        ScriptCompilationResult compilation,
        string reason
    ) {
        ScriptExecutionIdentity next = Next();
        Exception failure = Assert.ThrowsAny<Exception>(() => Stage(next, compilation));
        Assert.True(failure is InvalidDataException or IOException, failure.ToString());
        Assert.True(File.Exists(Trace(next) + ".failure"), failure.ToString());
        Assert.Contains(reason, ReadFailure(next), StringComparison.Ordinal);
        AssertExited(next);
        Advance();
    }

    internal string[] RunSnapshots(
        ScriptCompilationResult compilation,
        string scenario,
        params string[] commands
    ) {
        File.WriteAllLines(Path.Combine(m_fixture.projectRoot, "commands"), commands);
        Publish(compilation, scenario);
        return File.ReadAllLines(Trace(m_active!.Value) + ".results");
    }

    internal double ReadControl()
        => double.Parse(File.ReadAllText(Trace(m_active!.Value) + ".left"), CultureInfo.InvariantCulture);

    private void Stage(
        ScriptExecutionIdentity next,
        ScriptCompilationResult compilation
    ) {
        string project = m_fixture.projectRoot;
        if (m_active is not { } previous)
        {
            Assert.True(m_supervisor.StageCompilationAsync(next, project, compilation).AsTask().GetAwaiter().GetResult());
            return;
        }
        ScriptExecutionCheckpoint? checkpoint = m_supervisor.CaptureCheckpointAsync(previous).AsTask().GetAwaiter().GetResult();
        Assert.NotNull(checkpoint);
        bool staged = m_supervisor.StageCompilationHandoffAsync(next, project, compilation, checkpoint)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        Assert.True(staged);
    }

    private void Advance()
    {
        ScriptExecutionIdentity active = m_active!.Value;
        Assert.True(m_supervisor.HasAuthority(active));
        Assert.DoesNotContain(
            m_fixture.host.modules.modules,
            static module => module.domain is AssemblyDomain.InnoPlugin or AssemblyDomain.InnoScripting
        );
        try
        {
            Assert.True(m_supervisor.AdvanceFrameAsync(active, 0.016f).AsTask().GetAwaiter().GetResult());
        }
        catch (Exception failure)
        {
            throw new InvalidOperationException(ReadFailure(active), failure);
        }
    }

    private ProcessStartInfo Launch()
    {
        var launch = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet");
        launch.ArgumentList.Add(typeof(AuthoringTestHost).Assembly.Location);
        launch.ArgumentList.Add("--plugin");
        launch.ArgumentList.Add(m_fixture.projectRoot);
        launch.ArgumentList.Add(m_scenario);
        return launch;
    }

    private ScriptExecutionIdentity Next() => new(m_supervisor.productBuildID, m_sessionID, ++m_generation);

    private string Trace(ScriptExecutionIdentity identity) => Path.Combine(m_fixture.projectRoot, $"plugin-{identity.generation}");

    private int ProcessID(ScriptExecutionIdentity identity)
        => int.Parse(File.ReadAllText(Trace(identity)), CultureInfo.InvariantCulture);

    private string ReadFailure(ScriptExecutionIdentity identity)
    {
        string path = Trace(identity) + ".failure";
        return File.Exists(path) ? File.ReadAllText(path) : $"Plugin worker {identity.generation} failed.";
    }

    private void AssertRetired(ScriptExecutionIdentity identity)
    {
        AssertExited(identity);
        Assert.True(File.Exists(Trace(identity) + ".retired"), ReadFailure(identity));
    }

    private void AssertExited(ScriptExecutionIdentity identity)
    {
        Assert.False(m_supervisor.HasAuthority(identity));
        int pid = ProcessID(identity);
        try
        {
            using Process process = Process.GetProcessById(pid);
            Assert.True(process.HasExited);
        }
        catch (ArgumentException)
        {
            // The supervisor already reaped this process.
        }
    }
}
