using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;

namespace Inno.Build.Toolchains.Integration.Tests;

[Collection("Build pipeline serialization")]
public sealed class ToolchainProcessTests : IDisposable
{
    private const int RETIREMENT_WINDOW_MILLISECONDS = 2000;
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoToolchainProcessTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        string root = Path.GetFullPath(m_root);
        string owner = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "InnoToolchainProcessTests"))
                       + Path.DirectorySeparatorChar;
        if (!root.StartsWith(owner, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The process fixture directory escaped its temporary owner.");
        }
        long started = Stopwatch.GetTimestamp();
        while (Directory.Exists(root))
        {
            try
            {
                Directory.Delete(root, recursive: true);
                return;
            }
            catch (IOException exception) when ((exception.HResult is unchecked((int)0x8007_0020)
                                                 or unchecked((int)0x8007_0021))
                                                && Stopwatch.GetElapsedTime(started).TotalMilliseconds < RETIREMENT_WINDOW_MILLISECONDS)
            {
                // Process termination does not promise that filesystem observers have released the directory.
                // Retry only sharing/lock violations; persistent failures and all other errors remain visible.
                Thread.Sleep(25);
            }
        }
    }

    [Fact]
    public async Task CancellationAndOutputFailureTerminateTheProcessTree()
    {
        Directory.CreateDirectory(m_root);
        string marker = Path.Combine(m_root, "processes.txt");
        (string executable, string assembly) = await BuildTreeAsync();
        await VerifyCancellationAsync(executable, assembly, marker);
        File.Delete(marker);
        await VerifyOutputFailureAsync(executable, assembly, marker);
    }

    [Fact]
    public async Task VerboseFailuresDrainBothPipesAndPreserveTheLastDiagnostic()
    {
        Directory.CreateDirectory(m_root);
        (string executable, string assembly) = await BuildTreeAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m_toolchainEnvironment.RunAsync(executable, [assembly, "verbose"], m_root, cancellationToken: timeout.Token));
        string owner = Path.Combine(Path.GetTempPath(), "InnoEngine", "logs", "native");
        int offset = failure.Message.IndexOf(owner, StringComparison.Ordinal);
        Assert.True(offset >= 0, failure.Message);
        string log = failure.Message[offset..];
        string text = File.ReadAllText(log);
        Assert.Contains("last output", text);
        Assert.Contains("last error", text);
        Assert.True(text.Length > 512 * 1024);
        File.Delete(log);
    }

    [Fact]
    public async Task SingleNodeSdkCommandsLeaveCapacityForLiveReaders()
    {
        Directory.CreateDirectory(m_root);
        string executable = ToolchainEnvironment.ResolveExecutable("dotnet");
        File.WriteAllText(Path.Combine(m_root, "Quota.proj"), """
            <Project DefaultTargets="Build">
              <Target Name="Build">
                <WriteLinesToFile File="quota.txt" Lines="$(INNO_JOB_QUOTA)" Overwrite="true" />
              </Target>
            </Project>
            """);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var singleNode = new ToolchainEnvironment(allowParallelism: false);
        await singleNode.RunAsync(
            executable,
            ["build", "Quota.proj", "-m:1", "-nr:false"],
            m_root,
            cancellationToken: budget.Token
        );
        Assert.Equal("1", File.ReadAllText(Path.Combine(m_root, "quota.txt")).Trim());
    }

    [Fact]
    public async Task RawRunnerRejectsFailedAndAlreadyCanceledTools()
    {
        Directory.CreateDirectory(m_root);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m_toolchainEnvironment.RunAsync(
            "dotnet",
            "--inno-invalid-option",
            m_root,
            CancellationToken.None
        ));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => m_toolchainEnvironment.RunAsync(
            "inno-missing-tool",
            string.Empty,
            m_root,
            cancellation.Token
        ));
    }

    private async Task VerifyCancellationAsync(
        string executable,
        string assembly,
        string marker
    ) {
        using var cancellation = new CancellationTokenSource();
        Task running = m_toolchainEnvironment.RunAsync(executable, Quote(assembly), m_root, cancellation.Token);
        int[] processes = [];
        try
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(15);
            while (!File.Exists(marker) && !running.IsCompleted && DateTime.UtcNow < deadline)
            {
                await Task.Delay(25);
            }
            Assert.True(File.Exists(marker), "The process tree did not reach its waiting stage.");
            processes = Array.ConvertAll(File.ReadAllText(marker).Trim().Split(','), int.Parse);
            Assert.Equal(2, processes.Length);
            Assert.All(processes, processID => Assert.True(IsRunning(processID)));

            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.All(processes, processID => Assert.False(IsRunning(processID)));
        }
        finally
        {
            cancellation.Cancel();
            foreach (int processID in processes)
            {
                if (!IsRunning(processID))
                {
                    continue;
                }
                using Process process = Process.GetProcessById(processID);
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private async Task VerifyOutputFailureAsync(
        string executable,
        string assembly,
        string marker
    ) {
        using var failing = new FailingWriter();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Task? running = null;
        try
        {
            running = m_toolchainEnvironment.RunAsync(
                executable,
                [assembly, "stderr"],
                m_root,
                null,
                TextWriter.Null,
                failing,
                cancellation.Token
            );

            IOException failure = await Assert.ThrowsAsync<IOException>(() => running.WaitAsync(TimeSpan.FromSeconds(10)));

            Assert.Equal("Output destination failed.", failure.Message);
            Assert.True(File.Exists(marker), "The process tree did not reach its output stage.");
            int[] processes = Array.ConvertAll(File.ReadAllText(marker).Trim().Split(','), int.Parse);
            Assert.Equal(2, processes.Length);
            Assert.All(processes, processID => Assert.False(IsRunning(processID)));
        }
        finally
        {
            cancellation.Cancel();
            if (running is not null)
            {
                try
                {
                    await running.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (Exception)
                {
                    // Observe the failure after requesting cleanup, including a timed-out assertion.
                }
            }
        }
    }

    private async Task<(string executable, string assembly)> BuildTreeAsync()
    {
        string executable = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        File.WriteAllText(Path.Combine(m_root, "Tree.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(m_root, "Program.cs"), """
            using System.Diagnostics;
            using System.Reflection;

            if (args is ["verbose"])
            {
                for (int index = 0; index < 1024; index++)
                {
                    Console.WriteLine(new string('x', 256));
                    Console.Error.WriteLine(new string('y', 256));
                }
                Console.WriteLine("last output");
                Console.Error.WriteLine("last error");
                Environment.ExitCode = 3;
                return;
            }
            if (args is ["child"]) { Thread.Sleep(Timeout.Infinite); return; }
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            start.ArgumentList.Add("child");
            using Process child = Process.Start(start)!;
            File.WriteAllText("processes.pending", $"{Environment.ProcessId},{child.Id}");
            File.Move("processes.pending", "processes.txt");
            if (args is ["stderr"]) { Console.Error.WriteLine("ready"); }
            child.WaitForExit();
            """);
        await m_toolchainEnvironment.RunAsync(executable, ["build", "Tree.csproj", "--disable-build-servers"], m_root);
        return (executable, Path.Combine(m_root, "bin/Debug/net10.0/Tree.dll"));
    }

    private static string Quote(string argument) => '"' + argument.Replace("\"", "\\\"", StringComparison.Ordinal) + '"';

    private static bool IsRunning(int processID)
    {
        try
        {
            using Process process = Process.GetProcessById(processID);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed class FailingWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value) => throw new IOException("Output destination failed.");

        public override Task WriteLineAsync(string? value) => Task.FromException(new IOException("Output destination failed."));
    }
}
