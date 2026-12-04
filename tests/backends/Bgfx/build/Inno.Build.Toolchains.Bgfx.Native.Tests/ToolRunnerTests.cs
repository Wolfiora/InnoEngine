using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Xunit;
using Xunit.Abstractions;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Native.LibraryLoading;

namespace Inno.Build.Toolchains.Bgfx.Native.Tests;

public sealed class ToolRunnerTests
{
    private const int C_OUTPUT_LINE_COUNT = 12_000;
    private readonly ITestOutputHelper m_output;

    public ToolRunnerTests(ITestOutputHelper output)
    {
        m_output = output;
    }

    [Fact]
    public void RunUsesExplicitlyDeployedTools()
    {
        foreach (BgfxTool tool in Enum.GetValues<BgfxTool>())
        {
            string toolName = tool.ToString().ToLowerInvariant();
            ToolRunResult result = new ToolRunner().Run(tool, ["--help"]);
            Assert.InRange(result.exitCode, 0, 1);
            Assert.False(string.IsNullOrWhiteSpace(result.standardOutput + result.standardError));
            AssertToolExists(toolName);
        }
    }

    [Fact]
    public async Task WindowsRunPreservesEmptyQuotedAndUnicodeArguments()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        string scriptPath = Path.Combine(temporary.DirectoryPath, "echo arguments.ps1");
        string outputPath = Path.Combine(temporary.DirectoryPath, "arguments.json");
        File.WriteAllText(
            scriptPath,
            """
            $received = @($args[0..($args.Length - 2)])
            $json = ConvertTo-Json -InputObject $received -Compress
            [System.IO.File]::WriteAllText($args[-1], $json, [System.Text.UTF8Encoding]::new($false))
            [Console]::WriteLine('captured')
            """
        );
        string[] expected =
        [
            string.Empty,
            "two words",
            "quote\"value",
            "backslash\\\"quote",
            @"trailing\",
            @"space trailing\",
            "Gr\u00FC\u00DFe \u4E16\u754C"
        ];
        List<string> arguments =
        [
            "-NoProfile",
            "-NonInteractive",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            scriptPath,
            .. expected,
            outputPath
        ];
        string powerShellPath = GetPowerShellPath();
        string extendedPowerShellPath = @"\\?\" + powerShellPath;
        List<(string label, ToolRunResult? result, Exception? failure, string? outputHash, string[]? actual)> captures = [];

        async Task CaptureAsync(
            string label,
            Func<Task<ToolRunResult>> launch
        ) {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            ToolRunResult? result = null;
            Exception? failure = null;
            string? outputHash = null;
            string[]? actual = null;
            try
            {
                result = await launch();
            }
            catch (Exception error)
            {
                failure = error;
            }
            if (File.Exists(outputPath))
            {
                try
                {
                    byte[] outputBytes = await File.ReadAllBytesAsync(outputPath);
                    outputHash = Convert.ToHexString(SHA256.HashData(outputBytes));
                    using JsonDocument output = JsonDocument.Parse(outputBytes);
                    actual = output.RootElement.EnumerateArray()
                        .Select(static value => value.GetString() ?? string.Empty)
                        .ToArray();
                }
                catch (Exception error)
                {
                    failure ??= error;
                }
                File.Delete(outputPath);
            }
            captures.Add((label, result, failure, outputHash, actual));
            m_output.WriteLine(
                $"{label}: exit={result?.exitCode.ToString(CultureInfo.InvariantCulture) ?? "<not-started>"}; "
                + $"error='{failure?.GetType().Name}: {failure?.Message}'; "
                + $"stdout='{result?.standardOutput}'; stderr='{result?.standardError}'; outputSha256='{outputHash ?? "<absent>"}'"
            );
        }

        m_output.WriteLine(
            $"testHost='{Environment.ProcessPath}'; powerShell='{powerShellPath}'; "
            + $"argv=[{string.Join(", ", arguments.Select(static argument => $"'{argument}' ({argument.Length})"))}]"
        );
        await CaptureAsync(
            "Process.Start normal",
            () => RunWithProcessStartAsync(powerShellPath, arguments, temporary.DirectoryPath)
        );
        await CaptureAsync(
            "Process.Start explicit extended",
            () => RunWithProcessStartAsync(extendedPowerShellPath, arguments, temporary.DirectoryPath)
        );
        await CaptureAsync(
            "ToolRunner normal input",
            async () => await CreateToolRunner(powerShellPath).RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath)
        );
        await CaptureAsync(
            "ToolRunner explicit extended input",
            async () => await CreateToolRunner(extendedPowerShellPath).RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath)
        );

        (string label, ToolRunResult? result, Exception? failure, string? outputHash, string[]? actual) processStartNormal = captures[0];
        (string label, ToolRunResult? result, Exception? failure, string? outputHash, string[]? actual) processStartExtended = captures[1];
        (string label, ToolRunResult? result, Exception? failure, string? outputHash, string[]? actual) toolRunnerNormal = captures[2];
        (string label, ToolRunResult? result, Exception? failure, string? outputHash, string[]? actual) toolRunnerExtended = captures[3];
        Assert.Null(processStartNormal.failure);
        Assert.NotNull(processStartNormal.result);
        Assert.Equal(0, processStartNormal.result.exitCode);
        Assert.Equal("captured", processStartNormal.result.standardOutput.Trim());
        Assert.Empty(processStartNormal.result.standardError);
        Assert.Equal(expected, processStartNormal.actual);
        Assert.Equal(processStartNormal.failure?.GetType(), toolRunnerNormal.failure?.GetType());
        Assert.Equal(processStartNormal.failure?.Message, toolRunnerNormal.failure?.Message);
        Assert.Equal(processStartNormal.result.exitCode, toolRunnerNormal.result?.exitCode);
        Assert.Equal(processStartNormal.result.standardOutput, toolRunnerNormal.result?.standardOutput);
        Assert.Equal(processStartNormal.result.standardError, toolRunnerNormal.result?.standardError);
        Assert.Equal(processStartNormal.outputHash, toolRunnerNormal.outputHash);
        Assert.Equal(expected, toolRunnerNormal.actual);
        Assert.Equal(processStartExtended.failure?.GetType(), toolRunnerExtended.failure?.GetType());
        Assert.Equal(processStartExtended.failure?.Message, toolRunnerExtended.failure?.Message);
        Assert.Equal(processStartExtended.result?.exitCode, toolRunnerExtended.result?.exitCode);
        Assert.Equal(processStartExtended.result?.standardOutput, toolRunnerExtended.result?.standardOutput);
        Assert.Equal(processStartExtended.result?.standardError, toolRunnerExtended.result?.standardError);
        Assert.Equal(processStartExtended.outputHash, toolRunnerExtended.outputHash);
        Assert.Equal(processStartExtended.actual, toolRunnerExtended.actual);
    }

    [Fact]
    public async Task ConcurrentWindowsRunsDrainBothRedirectedStreams()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        ToolRunner runner = CreateToolRunner(GetCommandInterpreterPath());
        string command = $"@echo off & for /L %i in (1,1,{C_OUTPUT_LINE_COUNT}) do (echo stdout&echo stderr 1>&2)";
        string[] arguments = ["/d", "/c", command];
        using var cancellation = new CancellationTokenSource();
        Task<ToolRunResult>[] launches = Enumerable.Range(0, 4)
            .Select(_ => runner.RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath, cancellation.Token).AsTask())
            .ToArray();

        try
        {
            ToolRunResult[] results = await Task.WhenAll(launches).WaitAsync(TimeSpan.FromSeconds(30));

            foreach (ToolRunResult result in results)
            {
                Assert.Equal(0, result.exitCode);
                Assert.Equal(C_OUTPUT_LINE_COUNT, CountLines(result.standardOutput));
                Assert.Equal(C_OUTPUT_LINE_COUNT, CountLines(result.standardError));
            }
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                await Task.WhenAll(launches);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Fact]
    public async Task ConcurrentQuickRunDrainsOutputWhileLongRunRemainsAlive()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        string scriptPath = Path.Combine(temporary.DirectoryPath, "long-run.ps1");
        string startedPath = Path.Combine(temporary.DirectoryPath, "long-run.started");
        string releasePath = Path.Combine(temporary.DirectoryPath, "long-run.release");
        string quickScriptPath = Path.Combine(temporary.DirectoryPath, "quick-run.ps1");
        string quickOutputPath = Path.Combine(temporary.DirectoryPath, "quick.stdout");
        string quickErrorPath = Path.Combine(temporary.DirectoryPath, "quick.stderr");
        File.WriteAllText(
            scriptPath,
            """
            [Console]::WriteLine("long-stdout")
            [Console]::Error.WriteLine("long-stderr")
            [System.IO.File]::WriteAllText($args[0], "started")
            while (-not [System.IO.File]::Exists($args[1])) {
                Start-Sleep -Milliseconds 25
            }
            [Console]::WriteLine("long-complete")
            [Console]::Error.WriteLine("long-error-complete")
            """
        );
        File.WriteAllText(
            quickScriptPath,
            """
            $standardOutput = [System.IO.File]::ReadAllBytes($args[0])
            [Console]::OpenStandardOutput().Write($standardOutput, 0, $standardOutput.Length)
            $standardError = [System.IO.File]::ReadAllBytes($args[1])
            [Console]::OpenStandardError().Write($standardError, 0, $standardError.Length)
            """
        );
        await File.WriteAllBytesAsync(
            quickOutputPath,
            Console.OutputEncoding.GetBytes("quick-stdout-\u00E9" + Environment.NewLine)
        );
        await File.WriteAllBytesAsync(
            quickErrorPath,
            Console.OutputEncoding.GetBytes("quick-stderr-\u00E9" + Environment.NewLine)
        );
        ToolRunner runner = CreateToolRunner(GetPowerShellPath());
        string[] sharedArguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass"];
        using var cancellation = new CancellationTokenSource();
        Task<ToolRunResult>? longRun = null;
        Task<ToolRunResult>? quickRun = null;

        try
        {
            longRun = runner.RunAsync(
                BgfxTool.Texturec,
                [.. sharedArguments, "-File", scriptPath, startedPath, releasePath],
                temporary.DirectoryPath,
                cancellation.Token
            ).AsTask();
            await WaitForFileAsync(startedPath, longRun!, TimeSpan.FromSeconds(10));

            quickRun = runner.RunAsync(
                BgfxTool.Texturec,
                [.. sharedArguments, "-File", quickScriptPath, quickOutputPath, quickErrorPath],
                temporary.DirectoryPath,
                cancellation.Token
            ).AsTask();
            ToolRunResult quickResult = await quickRun.WaitAsync(TimeSpan.FromSeconds(3));

            Assert.False(longRun.IsCompleted);
            Assert.Equal(0, quickResult.exitCode);
            Assert.Equal("quick-stdout-\u00E9", quickResult.standardOutput.Trim());
            Assert.Equal("quick-stderr-\u00E9", quickResult.standardError.Trim());

            File.WriteAllText(releasePath, "release");
            ToolRunResult longResult = await longRun.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(0, longResult.exitCode);
            Assert.Contains("long-complete", longResult.standardOutput);
            Assert.Contains("long-error-complete", longResult.standardError);
        }
        finally
        {
            if (longRun is not null) File.WriteAllText(releasePath, "release");
            cancellation.Cancel();
            Task<ToolRunResult>[] launches = new[] { longRun, quickRun }.OfType<Task<ToolRunResult>>().ToArray();
            try
            {
                await Task.WhenAll(launches);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Fact]
    public async Task WindowsCancellationTerminatesDescendantProcess()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        string scriptPath = Path.Combine(temporary.DirectoryPath, "spawn-descendant.ps1");
        string childIDPath = Path.Combine(temporary.DirectoryPath, "child.pid");
        File.WriteAllText(
            scriptPath,
            """
            $child = Start-Process -FilePath "$PSHOME\powershell.exe" -ArgumentList @('-NoProfile', '-NonInteractive', '-Command', 'Start-Sleep -Seconds 60') -NoNewWindow -PassThru
            [System.IO.File]::WriteAllText($args[0], $child.Id.ToString())
            Start-Sleep -Seconds 60
            """
        );
        ToolRunner runner = CreateToolRunner(GetPowerShellPath());
        string[] arguments = ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath, childIDPath];
        using var cancellation = new CancellationTokenSource();
        Task<ToolRunResult>? running = null;
        Process? childProcess = null;
        SafeProcessHandle? childHandle = null;

        try
        {
            running = runner.RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath, cancellation.Token).AsTask();
            await WaitForFileAsync(childIDPath, running!, TimeSpan.FromSeconds(10));
            int childID = int.Parse(await File.ReadAllTextAsync(childIDPath), CultureInfo.InvariantCulture);
            childProcess = Process.GetProcessById(childID);
            Assert.False(childProcess.HasExited);
            childHandle = childProcess.SafeHandle;
            Assert.False(childHandle.IsInvalid);
            Assert.False(childHandle.IsClosed);
            Assert.Same(childHandle, childProcess.SafeHandle);
            Assert.False(childProcess.HasExited);
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running!.WaitAsync(TimeSpan.FromSeconds(10)));
            await childProcess.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(childProcess.HasExited);
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                if (childProcess is not null)
                {
                    if (childHandle is not null)
                    {
                        Assert.Same(childHandle, childProcess.SafeHandle);
                        Assert.False(childHandle.IsClosed);
                    }
                    if (!childProcess.HasExited)
                    {
                        try
                        {
                            childProcess.Kill(entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (childProcess.HasExited)
                        {
                        }
                    }
                }
            }
            finally
            {
                try
                {
                    if (running is not null)
                    {
                        try
                        {
                            await running;
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
                finally
                {
                    if (childProcess is not null)
                    {
                        try
                        {
                            if (childHandle is not null)
                            {
                                Assert.Same(childHandle, childProcess.SafeHandle);
                                Assert.False(childHandle.IsClosed);
                            }
                            await childProcess.WaitForExitAsync();
                        }
                        finally
                        {
                            childProcess.Dispose();
                            GC.KeepAlive(childHandle);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public async Task FailedWindowsStartPreservesNativeErrorAndAllowsSubsequentStart()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        string invalidExecutable = Path.Combine(temporary.DirectoryPath, "invalid.exe");
        File.WriteAllText(invalidExecutable, "not an executable image");
        ToolRunner invalidRunner = CreateToolRunner(invalidExecutable);

        Win32Exception failure = await Assert.ThrowsAsync<Win32Exception>(
            () => invalidRunner.RunAsync(BgfxTool.Texturec, [], temporary.DirectoryPath).AsTask()
        );
        ToolRunResult result = await CreateToolRunner(GetCommandInterpreterPath()).RunAsync(
            BgfxTool.Texturec,
            ["/d", "/c", "exit 23"],
            temporary.DirectoryPath
        );

        Assert.NotEqual(0, failure.NativeErrorCode);
        Assert.Equal(23, result.exitCode);
    }

    [Fact]
    public async Task TexturecRunsFromNormalLongAndExtendedExecutablePaths()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var temporary = new TemporaryDirectory();
        string texturecPath = NativeDllLoader.FindNativeFile("texturec");
        Assert.True(File.Exists(texturecPath), $"The selected texturec tool is unavailable at '{texturecPath}'.");
        Assert.True(texturecPath.Length < 260, $"The comparison path is not normal length: {texturecPath}");
        string sourcePath = Path.Combine(temporary.DirectoryPath, "source.tga");
        string outputPath = Path.Combine(temporary.DirectoryPath, "output.ktx");
        await File.WriteAllBytesAsync(sourcePath, CreateTextureSourceTga());
        string[] arguments = ["-f", sourcePath, "-o", outputPath, "-t", "RGBA8", "--mips", "--validate"];
        string deployedBinaryHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(texturecPath)));
        ToolRunner normalRunner = CreateToolRunner(texturecPath);

        ToolRunResult normalResult = await normalRunner.RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath);

        Assert.True(
            normalResult.exitCode == 0,
            $"texturec failed for the normal executable path. stdout: {normalResult.standardOutput} stderr: {normalResult.standardError}"
        );
        byte[] normalOutput = await File.ReadAllBytesAsync(outputPath);
        Assert.NotEmpty(normalOutput);
        string normalOutputHash = Convert.ToHexString(SHA256.HashData(normalOutput));
        File.Delete(outputPath);

        string junctionPath = CreateLongJunctionPath(temporary.DirectoryPath, texturecPath);
        try
        {
            await CreateJunctionAsync(junctionPath, Path.GetDirectoryName(texturecPath)!);
            string longTexturecPath = Path.Combine(junctionPath, Path.GetFileName(texturecPath));
            Assert.True(longTexturecPath.Length > 260);
            Assert.Equal(
                deployedBinaryHash,
                Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(longTexturecPath)))
            );
            string extendedTexturecPath = @"\\?\" + longTexturecPath;
            Assert.True(extendedTexturecPath.Length > 260);
            Assert.Equal(
                deployedBinaryHash,
                Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(extendedTexturecPath)))
            );
            ToolRunner longRunner = CreateToolRunner(longTexturecPath);
            ToolRunner extendedRunner = CreateToolRunner(extendedTexturecPath);
            string junctionTargetPath = Path.GetDirectoryName(texturecPath)!;
            string plainBefore = DescribeTexturecLaunchContext(
                texturecPath,
                longTexturecPath,
                extendedTexturecPath,
                junctionPath,
                junctionTargetPath,
                temporary.DirectoryPath,
                sourcePath,
                outputPath,
                arguments
            );

            ToolRunResult? longResult = null;
            Exception? longFailure = null;
            try
            {
                longResult = await longRunner.RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath);
            }
            catch (Exception error)
            {
                longFailure = error;
            }

            string? longOutputHash = null;
            if (File.Exists(outputPath))
            {
                longOutputHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outputPath)));
            }
            string plainAfter = DescribeTexturecLaunchContext(
                texturecPath,
                longTexturecPath,
                extendedTexturecPath,
                junctionPath,
                junctionTargetPath,
                temporary.DirectoryPath,
                sourcePath,
                outputPath,
                arguments
            );
            if (File.Exists(outputPath)) File.Delete(outputPath);

            string extendedBefore = DescribeTexturecLaunchContext(
                texturecPath,
                longTexturecPath,
                extendedTexturecPath,
                junctionPath,
                junctionTargetPath,
                temporary.DirectoryPath,
                sourcePath,
                outputPath,
                arguments
            );
            ToolRunResult? extendedResult = null;
            Exception? extendedFailure = null;
            try
            {
                extendedResult = await extendedRunner.RunAsync(BgfxTool.Texturec, arguments, temporary.DirectoryPath);
            }
            catch (Exception error)
            {
                extendedFailure = error;
            }

            string? extendedOutputHash = null;
            if (File.Exists(outputPath))
            {
                extendedOutputHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outputPath)));
            }
            string extendedAfter = DescribeTexturecLaunchContext(
                texturecPath,
                longTexturecPath,
                extendedTexturecPath,
                junctionPath,
                junctionTargetPath,
                temporary.DirectoryPath,
                sourcePath,
                outputPath,
                arguments
            );

            m_output.WriteLine($"texturec='{texturecPath}'; deployedSha256='{deployedBinaryHash}'; testHost='{Environment.ProcessPath}'");
            m_output.WriteLine(DescribeTexturecLaunchOutcome("normal", null, normalResult, normalOutputHash));
            m_output.WriteLine(DescribeTexturecLaunchOutcome("plain-long", longFailure, longResult, longOutputHash));
            m_output.WriteLine(DescribeTexturecLaunchOutcome("extended-long", extendedFailure, extendedResult, extendedOutputHash));
            List<string> failures = [];
            string? plainFailure = DescribeTexturecLaunchFailure("plain-long", longFailure, longResult, plainBefore, plainAfter);
            string? extendedFailureText = DescribeTexturecLaunchFailure(
                "extended-long",
                extendedFailure,
                extendedResult,
                extendedBefore,
                extendedAfter
            );
            if (plainFailure is not null) failures.Add(plainFailure);
            if (extendedFailureText is not null) failures.Add(extendedFailureText);
            if (failures.Count > 0)
            {
                failures.Insert(
                    0,
                    string.Join(
                        Environment.NewLine,
                        "Launch attempts:",
                        DescribeTexturecLaunchOutcome("normal", null, normalResult, normalOutputHash),
                        DescribeTexturecLaunchOutcome("plain-long", longFailure, longResult, longOutputHash),
                        DescribeTexturecLaunchOutcome("extended-long", extendedFailure, extendedResult, extendedOutputHash)
                    )
                );
            }
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine + Environment.NewLine, failures));
            Assert.Equal(normalOutputHash, longOutputHash);
            Assert.Equal(normalOutputHash, extendedOutputHash);

            string deviceTexturecPath = @"\\.\" + texturecPath;
            if (File.Exists(outputPath)) File.Delete(outputPath);
            bool deviceReachable = File.Exists(deviceTexturecPath);
            string deviceStatus = deviceReachable
                                  ? $"device namespace: launch attempted for '{deviceTexturecPath}'"
                                  : $"device namespace: Unverified; executable unavailable at '{deviceTexturecPath}'";
            m_output.WriteLine(deviceStatus);
            if (deviceReachable)
            {
                ToolRunResult deviceResult = await CreateToolRunner(deviceTexturecPath).RunAsync(
                    BgfxTool.Texturec,
                    arguments,
                    temporary.DirectoryPath
                );
                string? deviceOutputHash = File.Exists(outputPath)
                                           ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outputPath)))
                                           : null;
                m_output.WriteLine(DescribeTexturecLaunchOutcome("device namespace", null, deviceResult, deviceOutputHash));
                Assert.Equal(0, deviceResult.exitCode);
                Assert.Equal(normalOutputHash, deviceOutputHash);
                File.Delete(outputPath);
            }

            string driveRoot = Path.GetPathRoot(texturecPath)!;
            string shareRoot = $@"\\localhost\{driveRoot[0]}$";
            string uncTexturecPath = Path.Combine(shareRoot, texturecPath[driveRoot.Length..]);
            if (File.Exists(outputPath)) File.Delete(outputPath);
            bool uncReachable = File.Exists(uncTexturecPath);
            string uncStatus = uncReachable
                               ? $"UNC namespace: launch attempted for '{uncTexturecPath}'"
                               : $"UNC namespace: Unverified; executable unavailable at '{uncTexturecPath}'";
            m_output.WriteLine(uncStatus);
            if (uncReachable)
            {
                ToolRunResult uncResult = await CreateToolRunner(uncTexturecPath).RunAsync(
                    BgfxTool.Texturec,
                    arguments,
                    temporary.DirectoryPath
                );
                string? uncOutputHash = File.Exists(outputPath)
                                        ? Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(outputPath)))
                                        : null;
                m_output.WriteLine(DescribeTexturecLaunchOutcome("UNC namespace", null, uncResult, uncOutputHash));
                Assert.Equal(0, uncResult.exitCode);
                Assert.Equal(normalOutputHash, uncOutputHash);
                File.Delete(outputPath);
            }
        }
        finally
        {
            if (Directory.Exists(junctionPath)) Directory.Delete(junctionPath);
        }
    }

    private static void AssertToolExists(string toolName)
    {
        string path = NativeDllLoader.FindNativeFile(toolName);
        Assert.True(File.Exists(path), $"The selected tool '{toolName}' is unavailable at '{path}'.");
    }

    private static byte[] CreateTextureSourceTga()
    {
        var bytes = new byte[18 + (2 * 2 * 4)];
        bytes[2] = 2;
        bytes[12] = 2;
        bytes[14] = 2;
        bytes[16] = 32;
        bytes[17] = 0x28;

        ReadOnlySpan<byte> pixels =
        [
            0x00, 0x00, 0xFF, 0xFF,
            0x00, 0xFF, 0x00, 0xFF,
            0xFF, 0x00, 0x00, 0xFF,
            0xFF, 0xFF, 0xFF, 0xFF
        ];
        pixels.CopyTo(bytes.AsSpan(18));
        return bytes;
    }

    private static string DescribeTexturecLaunchContext(
        string normalPath,
        string plainPath,
        string extendedPath,
        string junctionPath,
        string junctionTargetPath,
        string workingDirectory,
        string sourcePath,
        string outputPath,
        IReadOnlyList<string> arguments
    ) {
        string hostPath = Environment.ProcessPath ?? "<unknown>";
        string hostVersion = "<unavailable>";
        if (File.Exists(hostPath))
        {
            hostVersion = FileVersionInfo.GetVersionInfo(hostPath).FileVersion ?? "<unavailable>";
        }
        string hostHash = DescribeFileIdentity(hostPath);
        string sidecarManifest = hostPath + ".manifest";
        string manifestIdentity = $"no sidecar manifest; embedded manifest is part of host image {hostHash}";
        if (File.Exists(sidecarManifest))
        {
            manifestIdentity = DescribeFileIdentity(sidecarManifest);
        }

        return string.Join(
            Environment.NewLine,
            $"host path='{hostPath}' version='{hostVersion}' sha256='{hostHash}' manifest='{manifestIdentity}'",
            $"workingDirectory='{workingDirectory}' length={workingDirectory.Length} exists={Directory.Exists(workingDirectory)} parentCurrentDirectory='{Environment.CurrentDirectory}'",
            $"argv=[{string.Join(", ", arguments.Select(argument => $"'{argument}' ({argument.Length})"))}]",
            $"toolRunnerApplicationNames: normal='{DescribeNormalizedToolPath(normalPath)}'; plain='{DescribeNormalizedToolPath(plainPath)}'; extended='{DescribeNormalizedToolPath(extendedPath)}'",
            $"plainPathComponents=[{string.Join(", ", plainPath.Split(Path.DirectorySeparatorChar).Select(component => $"'{component}' ({component.Length})"))}]",
            DescribeFileState("normal", normalPath),
            DescribeFileState("plain-long", plainPath),
            DescribeFileState("extended-long", extendedPath),
            DescribeJunctionState(junctionPath, junctionTargetPath),
            DescribeFileState("source", sourcePath),
            DescribeFileState("output", outputPath)
        );
    }

    private static string? DescribeTexturecLaunchFailure(
        string pathForm,
        Exception? failure,
        ToolRunResult? result,
        string before,
        string after
    ) {
        if (failure is null && result?.exitCode == 0) return null;
        string exception = failure switch
        {
            Win32Exception win32 => $"{failure.GetType().FullName}: nativeErrorCode={win32.NativeErrorCode}; canonical='{new Win32Exception(win32.NativeErrorCode).Message}'; message='{win32.Message}'",
            null => $"exitCode={result?.exitCode}; stdout='{result?.standardOutput}'; stderr='{result?.standardError}'",
            _ => $"{failure.GetType().FullName}: {failure.Message}"
        };
        return $"texturec {pathForm} launch failed: {exception}{Environment.NewLine}before:{Environment.NewLine}{before}{Environment.NewLine}after:{Environment.NewLine}{after}";
    }

    private static string DescribeTexturecLaunchOutcome(
        string pathForm,
        Exception? failure,
        ToolRunResult? result,
        string? outputHash
    ) {
        string outcome = failure switch
        {
            Win32Exception win32 => $"nativeErrorCode={win32.NativeErrorCode}; canonical='{new Win32Exception(win32.NativeErrorCode).Message}'; message='{win32.Message}'",
            { } error => $"exception={error.GetType().FullName}: {error.Message}",
            _ => $"exitCode={result?.exitCode}; stdout='{result?.standardOutput}'; stderr='{result?.standardError}'"
        };
        return $"{pathForm}: {outcome}; outputSha256='{outputHash ?? "<absent>"}'";
    }

    private static string DescribeFileState(
        string label,
        string path
    ) {
        string identity = DescribeFileIdentity(path);
        return $"{label} path='{path}' length={path.Length} exists={File.Exists(path)} identity='{identity}'";
    }

    private static string DescribeFileIdentity(string path)
    {
        try
        {
            if (!File.Exists(path)) return "<absent>";
            byte[] bytes = File.ReadAllBytes(path);
            return $"bytes={bytes.Length} sha256={Convert.ToHexString(SHA256.HashData(bytes))}";
        }
        catch (Exception error)
        {
            return $"<read failed: {error.GetType().Name}: {error.Message}>";
        }
    }

    private static string DescribeJunctionState(
        string junctionPath,
        string expectedTarget
    ) {
        try
        {
            var junction = new DirectoryInfo(junctionPath);
            string target = junction.ResolveLinkTarget(returnFinalTarget: false)?.FullName ?? "<unresolved>";
            return $"junction='{junctionPath}' length={junctionPath.Length} exists={junction.Exists} attributes={File.GetAttributes(junctionPath)} linkTarget='{junction.LinkTarget}' resolvedTarget='{target}' expectedTarget='{expectedTarget}' expectedTargetExists={Directory.Exists(expectedTarget)}";
        }
        catch (Exception error)
        {
            return $"junction='{junctionPath}' length={junctionPath.Length} expectedTarget='{expectedTarget}' stateReadFailed='{error.GetType().Name}: {error.Message}'";
        }
    }

    private static string DescribeNormalizedToolPath(string path)
    {
        try
        {
            string frozenPath = Path.GetFullPath(path);
            string ownerPath = Path.GetFullPath(Path.GetDirectoryName(frozenPath)!);
            string applicationName = Path.Combine(ownerPath, Path.GetFileName(frozenPath));
            return $"{applicationName} ({applicationName.Length})";
        }
        catch (Exception error)
        {
            return $"<normalization failed: {error.GetType().Name}: {error.Message}>";
        }
    }

    private static ToolRunner CreateToolRunner(string executable)
        => new(
            new Dictionary<BgfxTool, string> { [BgfxTool.Texturec] = executable },
            Path.GetDirectoryName(executable)!
        );

    private static async Task<ToolRunResult> RunWithProcessStartAsync(
        string executable,
        IReadOnlyList<string> arguments,
        string workingDirectory
    ) {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        using Process process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("The Process.Start control did not start.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new ToolRunResult(process.ExitCode, await standardOutput, await standardError);
    }

    private static string GetCommandInterpreterPath() => Path.Combine(Environment.SystemDirectory, "cmd.exe");

    private static string GetPowerShellPath()
    {
        string path = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        Assert.True(File.Exists(path), $"The Windows PowerShell executable is unavailable at '{path}'.");
        return path;
    }

    private static int CountLines(string output)
        => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;

    private static string CreateLongJunctionPath(
        string temporaryPath,
        string executablePath
    ) {
        const string C_JUNCTION_NAME = "leased-deployment";
        int executableSuffixLength = 1 + Path.GetFileName(executablePath).Length;
        int junctionLength = 260 - executableSuffixLength + 1;
        int directoryNameLength = junctionLength - temporaryPath.Length - C_JUNCTION_NAME.Length - 2;
        if (directoryNameLength is <= 0 or > 255)
        {
            throw new InvalidOperationException("The test temporary root cannot contain a long executable alias.");
        }
        string parent = Path.Combine(temporaryPath, new string('a', directoryNameLength));
        Directory.CreateDirectory(parent);
        string junctionPath = Path.Combine(parent, C_JUNCTION_NAME);
        if (junctionPath.Length + executableSuffixLength <= 260 || junctionPath.Length >= 260)
        {
            throw new InvalidOperationException("The test junction does not create a path beyond MAX_PATH.");
        }
        return junctionPath;
    }

    private static async Task CreateJunctionAsync(
        string junctionPath,
        string targetPath
    ) {
        var startInfo = new ProcessStartInfo(GetCommandInterpreterPath())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junctionPath);
        startInfo.ArgumentList.Add(targetPath);
        using Process process = Process.Start(startInfo)
                                ?? throw new InvalidOperationException("The test junction command did not start.");
        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string output = await standardOutput;
        string error = await standardError;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"The test junction could not be created. stdout: {output} stderr: {error}"
            );
        }
    }

    private static async Task WaitForFileAsync(
        string path,
        Task<ToolRunResult> processTask,
        TimeSpan timeout
    ) {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (!File.Exists(path))
        {
            if (processTask.IsCompleted)
            {
                ToolRunResult result = await processTask;
                throw new InvalidOperationException(
                    $"The child exited before publishing '{path}'. exitCode={result.exitCode}; stdout='{result.standardOutput}'; stderr='{result.standardError}'"
                );
            }
            if (elapsed.Elapsed >= timeout)
            {
                throw new TimeoutException($"The child process did not publish its identifier at '{path}'.");
            }
            await Task.Delay(25);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            this.DirectoryPath = Path.Combine(Path.GetTempPath(), $"Inno.ToolRunnerTests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(DirectoryPath);
        }

        public string DirectoryPath { get; }

        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
