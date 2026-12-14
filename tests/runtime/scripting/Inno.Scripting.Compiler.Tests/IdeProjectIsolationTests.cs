using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Testing.Source;

namespace Inno.Scripting.Compiler.Tests;

/// <summary>
/// Verifies that generated script projects and nested solutions retain their own build inputs.
/// </summary>
public sealed class IdeProjectIsolationTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new(allowParallelism: false);

    /// <summary>
    /// Replaces a stale analyzer without modifying the image held by an existing IDE reader.
    /// </summary>
    [Fact]
    public void RegenerationPublishesAWritableAnalyzerForNewReaders()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Counter.cs", "public sealed class Counter { }");
        Assert.True(fixture.Compile().success);
        fixture.compiler.GenerateProjectFiles();
        string project = Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj");
        string analyzer = ReadAnalyzerPath();
        byte[] expected = File.ReadAllBytes(analyzer);
        File.WriteAllText(analyzer, "stale");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(analyzer, UnixFileMode.UserRead);
        }
        using var reader = new FileStream(analyzer, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        fixture.compiler.GenerateProjectFiles();

        string replacement = ReadAnalyzerPath();
        Assert.NotEqual(analyzer, replacement);
        Assert.Equal('s', (char)reader.ReadByte());
        Assert.True(File.Exists(analyzer));
        Assert.Equal(expected, File.ReadAllBytes(replacement));
        Assert.False(new FileInfo(replacement).IsReadOnly);

        string ReadAnalyzerPath()
            => Assert.IsType<XAttribute>(
                Assert.Single(XDocument.Load(project).Descendants("Analyzer")).Attribute("Include")
            ).Value;
    }

    /// <summary>
    /// Builds both generated script projects without importing unrelated repository configuration.
    /// </summary>
    /// <returns>
    /// Completion after the SDK restores and builds the generated solution with hostile ambient build files present.
    /// </returns>
    [Fact]
    public async Task GeneratedProjectsIgnoreAmbientBuildConfiguration()
    {
        using var fixture = new CompilerFixture();
        fixture.Write("Counter.cs", "public sealed class Counter { public int count { get; set => field = value; } = 3; }");
        Assert.True(fixture.Compile().success);
        fixture.compiler.GenerateProjectFiles();
        foreach (string kind in new[] { "props", "targets" })
        {
            File.WriteAllText(Path.Combine(fixture.projectRoot, "Directory.Build." + kind), $$"""
                <Project>
                  <Target Name="RejectAmbient{{kind}}" BeforeTargets="PrepareForBuild">
                    <Error Text="An unrelated Directory.Build.{{kind}} entered the script project." />
                  </Target>
                </Project>
                """);
        }
        DotNetSdkDescriptor sdk = await ResolveSdkAsync(Path.Combine(fixture.projectRoot, "Inno.GameScripts.csproj"));
        await m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [sdk.cliPath, "build", "InnoProject.sln", "--disable-build-servers", "-m:1", "-nr:false", "-v:quiet"],
            fixture.projectRoot,
            m_dotNetSdkEnvironment.Create(sdk.hostPath),
            CancellationToken.None
        );
    }

    /// <summary>
    /// Restores a solution beneath the checkout without replacing its graph with the engine solution.
    /// </summary>
    /// <returns>
    /// Completion after the nested project's own assets file exists following a normal SDK solution restore.
    /// </returns>
    [Fact]
    public async Task NestedSolutionRestoresOnlyItsOwnProjects()
    {
        string repository = TestRepository.GetRoot(typeof(IdeProjectIsolationTests).Assembly);
        using ProcessOwnedDirectory owner = await ProcessOwnedDirectory.CreateAsync(
            Path.Combine(repository, "artifacts", "acceptance", "nested-solution-tests")
        );
        string project = Path.Combine(owner.directory, "Nested.csproj");
        File.WriteAllText(project, """
            <Project>
              <PropertyGroup>
                <ImportDirectoryBuildProps>false</ImportDirectoryBuildProps>
                <ImportDirectoryBuildTargets>false</ImportDirectoryBuildTargets>
              </PropertyGroup>
              <Import Project="Sdk.props" Sdk="Microsoft.NET.Sdk" />
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <LangVersion>14.0</LangVersion>
                <ImplicitUsings>disable</ImplicitUsings>
              </PropertyGroup>
              <Import Project="Sdk.targets" Sdk="Microsoft.NET.Sdk" />
            </Project>
            """);
        DotNetSdkDescriptor sdk = await ResolveSdkAsync(project);
        await m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [sdk.cliPath, "new", "sln", "--format", "sln", "--name", "Nested"],
            owner.directory,
            m_dotNetSdkEnvironment.Create(sdk.hostPath),
            CancellationToken.None
        );
        await m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [sdk.cliPath, "sln", "Nested.sln", "add", "Nested.csproj"],
            owner.directory,
            m_dotNetSdkEnvironment.Create(sdk.hostPath),
            CancellationToken.None
        );
        await m_toolchainEnvironment.RunAsync(
            sdk.hostPath,
            [sdk.cliPath, "restore", "Nested.sln", "--disable-build-servers", "-m:1", "-nr:false"],
            owner.directory,
            m_dotNetSdkEnvironment.Create(sdk.hostPath),
            CancellationToken.None
        );
        Assert.True(File.Exists(Path.Combine(owner.directory, "obj", "project.assets.json")));
    }

    private static ValueTask<DotNetSdkDescriptor> ResolveSdkAsync(string project)
    {
        var dotNetSdkResolver = new DotNetSdkResolver();
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        return dotNetSdkResolver.ResolveAsync(host, project);
    }
}
