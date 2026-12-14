using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Build.Managed;
using Inno.Build.Managed.DotNet;
using Inno.Build.Toolchains;
using Inno.Build.WindowsX64;
using Inno.Testing.Source;

namespace Inno.Build.Integration.Tests;

public sealed class FileProductPublicationTests : IDisposable
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly DotNetSdkResolver m_dotNetSdkResolver = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new(allowParallelism: false);
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoFileProductPublicationTests", Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("WindowsX64", "fixture.dll")]
    [InlineData("MacOSArm64", "libfixture.dylib")]
    public async Task SingleFilePublicationRetainsTheNativeClosureAndRejectsMissingInputs(
        string platform,
        string nativeFileName
    ) {
        string engine = TestRepository.GetRoot(typeof(FileProductPublicationTests).Assembly);
        string projectRoot = Path.Combine(m_root, new string('p', 70), new string('p', 70), "PlayerLink");
        Directory.CreateDirectory(projectRoot);
        string project = Path.Combine(projectRoot, "Player.csproj");
        File.Copy(
            Path.Combine(
                engine,
                "platforms",
                platform,
                "build",
                "Inno.Build." + platform,
                "Templates",
                platform + "Player.project.xml"
            ),
            project
        );
        if (platform == "WindowsX64")
        {
            File.Copy(Path.Combine(engine, "assets", "branding", "logo.ico"), Path.Combine(projectRoot, "logo.ico"));
        }
        File.Copy(Path.Combine(engine, "global.json"), Path.Combine(m_root, "global.json"));
        File.WriteAllText(Path.Combine(projectRoot, "Program.cs"), "using System; Console.WriteLine(\"Published\");");
        File.WriteAllText(Path.Combine(projectRoot, "PlayerDeploymentDefinition.g.cs"), "// The fixture has no game registrations.");
        string code = Path.Combine(m_root, "Code");
        Directory.CreateDirectory(code);
        string sourceAssembly = typeof(ManagedDeploymentID).Assembly.Location;
        File.Copy(sourceAssembly, Path.Combine(code, Path.GetFileName(sourceAssembly)));
        string nativeRelative = Path.Combine("native", "fixture", "target", nativeFileName);
        string nativeInput = Path.Combine(projectRoot, nativeRelative);
        Directory.CreateDirectory(Path.GetDirectoryName(nativeInput)!);
        File.Copy(sourceAssembly, nativeInput);

        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        IToolchainWorkspaceProvider workspaces = OperatingSystem.IsWindows()
                                                 ? new WindowsToolchainWorkspaceProvider()
                                                 : new PhysicalToolchainWorkspaceProvider();
        var compiler = new CoreClrDeploymentCompiler(host, [RuntimeInformation.RuntimeIdentifier], workspaces);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        DotNetSdkDescriptor selectedSdk = await m_dotNetSdkResolver.ResolveAsync(host, project, timeout.Token);
        XDocument definition = XDocument.Load(project);
        definition.Root!.Add(
            new XElement(
                "Target",
                new XAttribute("Name", "VerifySelectedSdk"),
                new XAttribute("BeforeTargets", "PrepareForBuild"),
                new XElement(
                    "Error",
                    new XAttribute("Condition", $"'$(NETCoreSdkVersion)' != '{selectedSdk.sdkIdentity}'"),
                    new XAttribute("Text", "Publication changed the project-selected SDK.")
                )
            )
        );
        definition.Save(project);
        string evaluated = await m_toolchainEnvironment.CaptureOutputAsync(
            selectedSdk.hostPath,
            [selectedSdk.cliPath, "msbuild", project, "-getItem:Content", "-nologo"],
            projectRoot,
            m_dotNetSdkEnvironment.Create(selectedSdk.hostPath),
            timeout.Token
        );
        using (JsonDocument items = JsonDocument.Parse(evaluated))
        {
            JsonElement content = Assert.Single(items.RootElement.GetProperty("Items").GetProperty("Content").EnumerateArray());
            Assert.Equal(nativeRelative, content.GetProperty("TargetPath").GetString());
        }
        string output = Path.Combine(m_root, "Published");
        ManagedDeploymentResult result;
        try
        {
            result = await compiler.CompileAsync(
                new ManagedDeploymentRequest(
                    project,
                    RuntimeInformation.RuntimeIdentifier,
                    code,
                    output,
                    Path.Combine(m_root, "Logs")
                ),
                timeout.Token
            );
        }
        catch (InvalidOperationException exception)
        {
            string[] observed = Directory.Exists(output)
                                ? Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                                : [];
            string layout = string.Join(", ", Array.ConvertAll(observed, file => Path.GetRelativePath(output, file)));
            throw new InvalidOperationException($"Publication output '{output}' contained [{layout}].", exception);
        }
        string deployed = Path.Combine(output, nativeRelative);
        Assert.Contains(nativeRelative, result.files);
        Assert.Equal(File.ReadAllBytes(nativeInput), File.ReadAllBytes(deployed));
        // PublishDir is also supplied by external SDK callers without a trailing separator.
        await m_toolchainEnvironment.RunAsync(
            selectedSdk.hostPath,
            [
                selectedSdk.cliPath,
                "msbuild",
                project,
                "-target:ValidateNativePublicationOutput",
                "-p:PublishDir=" + output,
                "-nologo",
                "-m:1",
                "-nodeReuse:false"
            ],
            projectRoot,
            m_dotNetSdkEnvironment.Create(selectedSdk.hostPath),
            timeout.Token
        );
        string[] executionPaths = File.ReadAllLines(Path.Combine(m_root, "Logs", "managed-working-directory.txt"));
        Assert.Equal(projectRoot, executionPaths[0]);
        if (OperatingSystem.IsWindows())
        {
            Assert.True(executionPaths[1].Length < projectRoot.Length);
            Assert.False(Directory.Exists(executionPaths[1]));
        }

        File.Delete(nativeInput);
        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await compiler.CompileAsync(
                new ManagedDeploymentRequest(
                    project,
                    RuntimeInformation.RuntimeIdentifier,
                    code,
                    Path.Combine(m_root, "Rejected"),
                    Path.Combine(m_root, "RejectedLogs")
                ),
                timeout.Token
            ));
        Assert.Contains("explicitly deployed native runtime closure", failure.Message);
        Assert.True(File.Exists(deployed));
    }

    public void Dispose()
    {
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }
}
