using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Testing.Source;

namespace Inno.Build.Integration.Tests;

public sealed class DevelopmentEntryBuildTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    [Theory]
    [InlineData("win-x64", false)]
    [InlineData("win-x64", true)]
    [InlineData("osx-arm64", false)]
    [InlineData("osx-arm64", true)]
    public async Task EditorEntryOwnsItsReferenceBuildWithoutEnablingDesignTimeBuilds(
        string sdkHost,
        bool designTime
    ) {
        string root = TestRepository.GetRoot(typeof(DevelopmentEntryBuildTests).Assembly);
        string dotnet = ToolchainEnvironment.ResolveExecutable("dotnet");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            dotnet,
            [
                "msbuild",
                "entry/InnoEngine.Editor/InnoEngine.Editor.csproj",
                "-nologo",
                "-p:BuildProjectReferences=false",
                "-p:OnlyReferenceAndBuildProjectsEnabledInSolutionConfiguration=true",
                "-p:BuildingInsideVisualStudio=true",
                "-p:NETCoreSdkRuntimeIdentifier=" + sdkHost,
                "-p:DesignTimeBuild=" + designTime.ToString().ToLowerInvariant(),
                "-getProperty:BuildProjectReferences,BuildingInsideVisualStudio,OnlyReferenceAndBuildProjectsEnabledInSolutionConfiguration",
                "-getItem:ProjectReference"
            ],
            root,
            m_dotNetSdkEnvironment.Create(dotnet),
            timeout.Token
        );
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement properties = document.RootElement.GetProperty("Properties");
        Assert.Equal(designTime ? "false" : "true", properties.GetProperty("BuildProjectReferences").GetString());
        Assert.Equal(designTime ? "true" : "false", properties.GetProperty("BuildingInsideVisualStudio").GetString());
        Assert.Equal("false", properties.GetProperty("OnlyReferenceAndBuildProjectsEnabledInSolutionConfiguration").GetString());
        JsonElement[] references = document.RootElement.GetProperty("Items")
            .GetProperty("ProjectReference")
            .EnumerateArray()
            .ToArray();
        JsonElement product = Assert.Single(
            references.Where(reference => (
                Path.GetRelativePath(root, reference.GetProperty("FullPath").GetString()!)
                    .Split(Path.DirectorySeparatorChar) is ["platforms", _, "editor", ..]
            ))
        );
        string platform = sdkHost == "win-x64" ? "WindowsX64" : "MacOSArm64";
        string project = $"Inno.Editor.{platform}";
        Assert.Equal(
            Path.Combine(root, "platforms", platform, "editor", project, project + ".csproj"),
            product.GetProperty("FullPath").GetString()
        );
        string[] roles = GetRoleNames(references);
        Assert.Contains("Inno.Scripting.Compiler", roles);
        Assert.Contains("Inno.Scripting.Reload", roles);
        Assert.Contains("Inno.Editor.ScriptExecution", roles);
        foreach (JsonElement reference in references)
        {
            string declarations = reference.TryGetProperty("AdditionalProperties", out JsonElement value)
                                  ? value.GetString() ?? string.Empty
                                  : string.Empty;
            Assert.Equal(!designTime, declarations.Split(';').Contains("BuildProjectReferences=true", StringComparer.Ordinal));
            Assert.Equal(!designTime, declarations.Split(';').Contains("BuildingInsideVisualStudio=false", StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task EditorPublicationRejectsAnAuthoringRoleFromAnotherBuild()
    {
        string root = TestRepository.GetRoot(typeof(DevelopmentEntryBuildTests).Assembly);
        string dotnet = ToolchainEnvironment.ResolveExecutable("dotnet");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        string staging = Directory.CreateTempSubdirectory("InnoEditorRoles").FullName;
        try
        {
            string built = Directory.CreateDirectory(Path.Combine(staging, "built")).FullName;
            string published = Directory.CreateDirectory(Path.Combine(staging, "published")).FullName;
            string[] arguments =
            [
                "msbuild",
                "entry/InnoEngine.Editor/InnoEngine.Editor.csproj",
                "-nologo",
                "-t:VerifyPublishedEditorRoles",
                "-p:TargetDir=" + built + Path.DirectorySeparatorChar,
                "-p:PublishDir=" + published + Path.DirectorySeparatorChar
            ];
            string output = await m_toolchainEnvironment.CaptureOutputAsync(
                dotnet,
                ["msbuild", "entry/InnoEngine.Editor/InnoEngine.Editor.csproj", "-nologo", "-getItem:ProjectReference"],
                root,
                m_dotNetSdkEnvironment.Create(dotnet),
                timeout.Token
            );
            using JsonDocument document = JsonDocument.Parse(output);
            JsonElement[] references = document.RootElement.GetProperty("Items")
                .GetProperty("ProjectReference")
                .EnumerateArray()
                .ToArray();
            foreach (string role in GetRoleNames(references))
            {
                string file = role + ".dll";
                File.WriteAllText(Path.Combine(built, file), file);
                File.Copy(Path.Combine(built, file), Path.Combine(published, file));
            }
            await m_toolchainEnvironment.RunAsync(dotnet, arguments, root, m_dotNetSdkEnvironment.Create(dotnet), timeout.Token);
            File.WriteAllText(Path.Combine(published, "Inno.Scripting.Reload.dll"), "another build");
            string log = Path.Combine(staging, "publish.log");
            await Assert.ThrowsAsync<InvalidOperationException>(() => m_toolchainEnvironment.RunAsync(
                dotnet,
                [..arguments, "-flp:logfile=" + log + ";verbosity=normal"],
                root,
                m_dotNetSdkEnvironment.Create(dotnet),
                timeout.Token
            ));
            Assert.Contains("Published Editor roles differ from the built product", File.ReadAllText(log));
        }
        finally
        {
            Directory.Delete(staging, recursive: true);
        }
    }

    private static string[] GetRoleNames(JsonElement[] references)
        => references
            .Where(static reference => reference.TryGetProperty("InnoEditorRole", out JsonElement role) && role.GetString() == "true")
            .Select(static reference => reference.GetProperty("Filename").GetString()!)
            .ToArray();
}
