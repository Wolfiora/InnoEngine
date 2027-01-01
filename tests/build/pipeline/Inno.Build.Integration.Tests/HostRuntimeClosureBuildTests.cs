using System;
using System.IO;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Testing.Source;

namespace Inno.Build.Integration.Tests;

public sealed class HostRuntimeClosureBuildTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new(allowParallelism: false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RuntimeDiscoveryReceivesPrivateDependenciesWithoutExposingTheirCompileAssets(bool exposeClosure)
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoHostClosure", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        root = new PhysicalPathResolver().Resolve(root);
        string engine = TestRepository.GetRoot(typeof(HostRuntimeClosureBuildTests).Assembly);
        string dotnet = ToolchainEnvironment.ResolveExecutable("dotnet");
        string artifacts = Path.Combine(root, "managed");
        try
        {
            string extension = WriteProject(
                root,
                "Inno.Fixture.Extension",
                string.Empty,
                "namespace Inno.Fixture.Extension; public sealed class Marker { }"
            );
            string referenced = WriteProject(
                root,
                "Inno.Fixture.Referenced",
                string.Empty,
                "namespace Inno.Fixture.Referenced; public sealed class Dependency { }"
            );
            string sibling = WriteProject(
                root,
                "Inno.Fixture.Sibling",
                $"<ItemGroup><ProjectReference Include=\"{Escape(referenced)}\" PrivateAssets=\"compile\" /></ItemGroup>",
                "namespace Inno.Fixture.Sibling; public sealed class Marker { public object Create() => new Inno.Fixture.Referenced.Dependency(); }"
            );
            string role = WriteProject(
                root,
                "Inno.Fixture.Role",
                string.Empty,
                "namespace Inno.Fixture.Role; public sealed class Worker { }"
            );
            string interactive = WriteProject(
                root,
                "Inno.Fixture.Interactive",
                $"<ItemGroup><ProjectReference Include=\"{Escape(role)}\" PrivateAssets=\"compile\" /></ItemGroup>",
                "namespace Inno.Fixture.Interactive; public sealed class Marker { public object Create() => new Inno.Fixture.Role.Worker(); }"
            );
            string library = WriteProject(
                root,
                "Inno.Fixture.Host",
                $"<PropertyGroup><InnoExposeRuntimeClosure>{exposeClosure.ToString().ToLowerInvariant()}</InnoExposeRuntimeClosure></PropertyGroup>"
                + $"<ItemGroup><ProjectReference Include=\"{Escape(extension)}\" PrivateAssets=\"compile\" />"
                + $"<ProjectReference Include=\"{Escape(interactive)}\" PrivateAssets=\"compile\" />"
                + $"<ProjectReference Include=\"{Escape(referenced)}\" PrivateAssets=\"compile\" /></ItemGroup>",
                """
                namespace Inno.Fixture.Host;
                public sealed class Marker
                {
                    public object Create() => new Inno.Fixture.Referenced.Dependency();
                    public object CreateWorker() => new Inno.Fixture.Interactive.Marker().Create();
                }
                """
            );
            string adapter = Path.Combine(
                engine,
                "backends",
                "DotNet",
                "runtime",
                "Inno.Adapter.Modules.DotNet",
                "Inno.Adapter.Modules.DotNet.csproj"
            );
            string application = WriteProject(
                root,
                "Host",
                "<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>"
                + $"<ItemGroup><ProjectReference Include=\"{Escape(sibling)}\" />"
                + $"<ProjectReference Include=\"{Escape(role)}\" PrivateAssets=\"compile\" />"
                + $"<ProjectReference Include=\"{Escape(library)}\" />"
                + $"<ProjectReference Include=\"{Escape(adapter)}\" /></ItemGroup>"
                + "<ItemGroup Condition=\"'$(PublishConflictingAsset)' == 'true'\">"
                + "<Content Include=\"$(MSBuildProjectFullPath)\" TargetPath=\"Inno.Fixture.Referenced.dll\" CopyToPublishDirectory=\"Always\" />"
                + "</ItemGroup>",
                """
                using System.Linq;
                using Inno.Adapter.Modules.DotNet;
                internal static class Program
                {
                    private static int Main()
                    {
                        _ = new Inno.Fixture.Sibling.Marker().Create();
                        _ = new Inno.Fixture.Host.Marker().Create();
                        if (new Inno.Fixture.Host.Marker().CreateWorker() is not Inno.Fixture.Role.Worker) return 14;
                        using var source = new DotNetAssemblyCatalogSource(typeof(Inno.Fixture.Host.Marker).Assembly);
                        return source.GetAssemblies().Any(assembly => assembly.GetName().Name == "Inno.Fixture.Extension") ? 0 : 13;
                    }
                }
                """
            );
            string[] properties = ["-p:ArtifactsPath=" + artifacts, "-p:UseSharedCompilation=false"];
            await m_toolchainEnvironment.RunAsync(
                dotnet,
                ["build", application, "-c", "Release", "--disable-build-servers", "-m:1", "-nr:false", ..properties],
                root,
                m_dotNetSdkEnvironment.Create(dotnet),
                CancellationToken.None
            );
            string executable = (await m_toolchainEnvironment.CaptureOutputAsync(
                dotnet,
                [
                    "msbuild",
                    application,
                    "-nologo",
                    "-m:1",
                    "-nr:false",
                    "-p:Configuration=Release",
                    "-getProperty:TargetPath",
                    ..properties
                ],
                root,
                m_dotNetSdkEnvironment.Create(dotnet),
                CancellationToken.None
            )).Trim();
            string output = Path.GetDirectoryName(executable)!;
            Assert.Equal(exposeClosure, File.Exists(Path.Combine(output, "Inno.Fixture.Extension.dll")));
            Assert.Equal(exposeClosure, File.Exists(Path.Combine(output, "Inno.Fixture.Host.deps.json")));
            if (exposeClosure)
            {
                await m_toolchainEnvironment.RunAsync(
                    dotnet,
                    [executable],
                    root,
                    m_dotNetSdkEnvironment.Create(dotnet),
                    CancellationToken.None
                );

                string published = Path.Combine(root, "published");
                await m_toolchainEnvironment.RunAsync(
                    dotnet,
                    ["publish", application, "-c", "Release", "--no-restore", "-o", published, "-m:1", "-nr:false", ..properties],
                    root,
                    m_dotNetSdkEnvironment.Create(dotnet),
                    CancellationToken.None
                );
                await m_toolchainEnvironment.RunAsync(
                    dotnet,
                    [Path.Combine(published, "Host.dll")],
                    root,
                    m_dotNetSdkEnvironment.Create(dotnet),
                    CancellationToken.None
                );

                string conflictLog = Path.Combine(root, "publish-conflict.log");
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    m_toolchainEnvironment.RunAsync(
                        dotnet,
                        [
                            "publish",
                            application,
                            "-c",
                            "Release",
                            "--no-build",
                            "-o",
                            published,
                            "-m:1",
                            "-nr:false",
                            "-p:PublishConflictingAsset=true",
                            "-flp:logfile=" + conflictLog + ";verbosity=normal",
                            ..properties
                        ],
                        root,
                        m_dotNetSdkEnvironment.Create(dotnet),
                        CancellationToken.None
                    ));
                Assert.Contains("NETSDK1152", File.ReadAllText(conflictLog));
            }
            else
            {
                InvalidOperationException unavailable = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    m_toolchainEnvironment.RunAsync(
                        dotnet,
                        [executable],
                        root,
                        m_dotNetSdkEnvironment.Create(dotnet),
                        CancellationToken.None
                    ));
                string diagnosticRoot = Path.Combine(Path.GetTempPath(), "InnoEngine", "logs", "native");
                int offset = unavailable.Message.IndexOf(diagnosticRoot, StringComparison.Ordinal);
                Assert.True(offset > 0, unavailable.Message);
                Assert.EndsWith("exit code 13.", unavailable.Message[..offset].TrimEnd());
                string diagnostic = unavailable.Message[offset..];
                Assert.True(File.Exists(diagnostic), diagnostic);
                File.Delete(diagnostic);
            }

            File.WriteAllText(
                Path.Combine(Path.GetDirectoryName(application)!, "ForbiddenCompile.cs"),
                "internal sealed class ForbiddenCompile { private readonly Inno.Fixture.Extension.Marker m_value = new(); }"
            );
            string compilerLog = Path.Combine(root, "negative-compile.log");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                m_toolchainEnvironment.RunAsync(
                    dotnet,
                    [
                        "build",
                        application,
                        "-c",
                        "Release",
                        "--no-restore",
                        "--disable-build-servers",
                        "-m:1",
                        "-nr:false",
                        "-flp:logfile=" + compilerLog + ";verbosity=normal",
                        ..properties
                    ],
                    root,
                    m_dotNetSdkEnvironment.Create(dotnet),
                    CancellationToken.None
                ));
            Assert.Contains("CS0234", File.ReadAllText(compilerLog));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static string WriteProject(
        string root,
        string name,
        string items,
        string source
    ) {
        string directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        string project = Path.Combine(directory, name + ".csproj");
        string engine = TestRepository.GetRoot(typeof(HostRuntimeClosureBuildTests).Assembly);
        File.WriteAllText(project, $"""
            <Project>
              <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>14.0</LangVersion>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsTestSupportProject>true</IsTestSupportProject>
                <InnoAssemblyDomain>InnoInternal</InnoAssemblyDomain>
                <InnoAssemblyScope>Editor</InnoAssemblyScope>
              </PropertyGroup>
              {items}
              <Import Project="{Escape(Path.Combine(engine, "Directory.Build.targets"))}" />
              <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
            </Project>
            """);
        File.WriteAllText(Path.Combine(directory, "Program.cs"), source);
        return project;
    }

    private static string Escape(string path) => SecurityElement.Escape(path)!;
}
