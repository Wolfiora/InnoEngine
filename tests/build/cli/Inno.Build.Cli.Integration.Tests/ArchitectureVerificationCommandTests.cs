using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Cli;

namespace Inno.Build.Cli.Integration.Tests;

public sealed class ArchitectureVerificationCommandTests
{
    private readonly BuildApplication m_buildApplication = new();

    [Fact]
    public async Task NativeVerificationRejectsTargetsWithoutAnEditorRunnerBeforeCreatingState()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoNativeVerifyCommand", Guid.NewGuid().ToString("N"));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        TextWriter previousOutput = Console.Out;
        TextWriter previousError = Console.Error;
        try
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "InnoEngine.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
            Console.SetOut(output);
            Console.SetError(output);
            int result = await m_buildApplication.RunAsync(
                ["verify-native", "--engine-root", root, "--target", "browser-wasm"],
                CancellationToken.None
            );
            Assert.Equal(1, result);
            Assert.Contains("requires a registered Editor test host", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("BGCS-CSHARP-ABI-PLAN", output.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "artifacts")));
        }
        finally
        {
            Console.SetOut(previousOutput);
            Console.SetError(previousError);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task VerifyRoutesToTheArchitectureCommandWithoutPreparingAProduct()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoVerifyCommand", Guid.NewGuid().ToString("N"));
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        TextWriter previousOutput = Console.Out;
        TextWriter previousError = Console.Error;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "services", "audio"));
            File.WriteAllText(
                Path.Combine(root, "InnoEngine.sln"),
                "Microsoft Visual Studio Solution File, Format Version 12.00"
            );
            File.WriteAllText(Path.Combine(root, "src", "services", "audio", "Probe.cs"), "global using System;");
            Console.SetOut(output);
            Console.SetError(output);
            int result = await m_buildApplication.RunAsync(["verify", root], CancellationToken.None);
            Assert.Equal(1, result);
            Assert.Contains("global using", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("INNO-TASK", output.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(root, "artifacts")));
        }
        finally
        {
            Console.SetOut(previousOutput);
            Console.SetError(previousError);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task VerifyMetadataUsesSdkReferencesForAnExternalPublicTypeByDefault()
    {
        const string PROJECT = "src/services/audio/Inno.Audio.Probe/Inno.Audio.Probe.csproj";
        string root = Path.Combine(Path.GetTempPath(), "InnoVerifyReferences", Guid.NewGuid().ToString("N"));
        string project = Path.Combine(root, PROJECT);
        TextWriter previousError = Console.Error;
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(project)!);
            File.WriteAllText(Path.Combine(root, "InnoEngine.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
            File.WriteAllText(project, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.ChangeExtension(project, ".cs"), """
                namespace Inno.Audio.Probe;

                /// <summary>
                /// Provides the current HTTP context.
                /// </summary>
                public abstract class Probe
                {
                    /// <summary>
                    /// Gets the current HTTP context.
                    /// </summary>
                    public abstract Microsoft.AspNetCore.Http.HttpContext context { get; }
                }
                """);
            string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
                          ?? Path.GetFullPath(
                              Path.Combine(
                                  RuntimeEnvironment.GetRuntimeDirectory(),
                                  "..",
                                  "..",
                                  "..",
                                  OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
                              )
                          );
            var start = new ProcessStartInfo(host) { WorkingDirectory = root, RedirectStandardOutput = true };
            start.ArgumentList.Add("build");
            start.ArgumentList.Add(project);
            using Process build = Process.Start(start)!;
            string output = await build.StandardOutput.ReadToEndAsync();
            await build.WaitForExitAsync();
            Assert.True(build.ExitCode == 0, output);

            Console.SetError(errors);
            int result = await m_buildApplication.RunAsync(
                ["verify", root, "--metadata-only", "--api-project", PROJECT],
                CancellationToken.None
            );

            Assert.True(result == 0, errors.ToString());
        }
        finally
        {
            Console.SetError(previousError);
            Directory.Delete(root, recursive: true);
        }
    }
}
