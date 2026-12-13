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
        string dotnet = m_toolchainEnvironment.ResolveExecutable("dotnet");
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
        foreach (JsonElement reference in references)
        {
            string declarations = reference.TryGetProperty("AdditionalProperties", out JsonElement value)
                                  ? value.GetString() ?? string.Empty
                                  : string.Empty;
            Assert.Equal(!designTime, declarations.Split(';').Contains("BuildProjectReferences=true", StringComparer.Ordinal));
            Assert.Equal(!designTime, declarations.Split(';').Contains("BuildingInsideVisualStudio=false", StringComparer.Ordinal));
        }
    }
}
