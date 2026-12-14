using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Testing.Source;

namespace Inno.Build.ProductProfiles.Integration.Tests;

public sealed class StaticGraphRestoreTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    private readonly PathBoundary m_paths = new();

    /// <summary>
    /// Preserves each supported SDK host's explicit product properties on runtime project references.
    /// </summary>
    /// <param name="sdkHost">
    /// The SDK host identity used to evaluate the development entry.
    /// </param>
    /// <param name="expectedTarget">
    /// The native target owned by the selected host product.
    /// </param>
    /// <returns>
    /// Completion after the SDK has evaluated the expected product and reference context.
    /// </returns>
    [Theory]
    [InlineData("win-x64", "windows-x64")]
    [InlineData("osx-arm64", "macos-arm64")]
    public async Task EditorHostRoutingPreservesTheProductReferenceContext(
        string sdkHost,
        string expectedTarget
    ) {
        string root = TestRepository.GetRoot(typeof(StaticGraphRestoreTests).Assembly);
        string host = ToolchainEnvironment.ResolveExecutable("dotnet");
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            host,
            [
                "msbuild",
                Path.Combine(root, "entry", "InnoEngine.Editor", "InnoEngine.Editor.csproj"),
                "-p:NETCoreSdkRuntimeIdentifier=" + sdkHost,
                "-getProperty:InnoNativeTarget,InnoProductBuildProperties",
                "-getItem:ProjectReference",
                "-nologo",
                "-nr:false"
            ],
            root,
            m_dotNetSdkEnvironment.Create(host),
            cancellation.Token
        );
        using JsonDocument evaluation = JsonDocument.Parse(output);
        JsonElement properties = evaluation.RootElement.GetProperty("Properties");
        Assert.Equal(expectedTarget, properties.GetProperty("InnoNativeTarget").GetString());
        string product = properties.GetProperty("InnoProductBuildProperties").GetString()!;
        Assert.True(File.Exists(product));
        foreach (JsonElement reference in evaluation.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray())
        {
            if (reference.TryGetProperty("OutputItemType", out JsonElement role) && role.GetString() == "Analyzer")
            {
                continue;
            }
            string context = reference.GetProperty("AdditionalProperties").GetString()!;
            Assert.Contains("InnoNativeTarget=" + expectedTarget, context);
            Assert.Contains("InnoProductBuildProperties=" + product, context);
        }
    }

    [Fact]
    public async Task DevelopmentEntryRestoresItsDirectProductReferenceOwners()
    {
        string root = TestRepository.GetRoot(typeof(StaticGraphRestoreTests).Assembly);
        string owner = Path.Combine(Path.GetTempPath(), "InnoEntryRestoreTests");
        string fixture = m_paths.Resolve(owner, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        try
        {
            string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
                          ?? ToolchainEnvironment.ResolveExecutable("dotnet");
            string entry = Path.Combine(root, "entry", "InnoEngine.Editor", "InnoEngine.Editor.csproj");
            string artifacts = Path.Combine(fixture, "managed");
            string[] common = ["-p:Configuration=Debug", "-p:ArtifactsPath=" + artifacts, "-nodeReuse:false"];
            using JsonDocument route = await EvaluateAsync(host, entry, common);
            JsonElement properties = route.RootElement.GetProperty("Properties");
            Assert.Equal(entry, properties.GetProperty("InnoProductRestoreProject").GetString());
            string product = properties.GetProperty("InnoDevelopmentEditorProject").GetString()!;
            Assert.True(File.Exists(product));
            string[] productProperties =
            [
                .. common,
                "-p:InnoNativeTarget=" + properties.GetProperty("InnoNativeTarget").GetString(),
                "-p:InnoToolTarget=" + properties.GetProperty("InnoToolTarget").GetString(),
                "-p:InnoProductBuildProperties=" + properties.GetProperty("InnoProductBuildProperties").GetString()
            ];
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await m_toolchainEnvironment.RunAsync(
                host,
                ["msbuild", entry, "-t:RestoreProductTargetGraph", "-v:quiet", .. common],
                root,
                m_dotNetSdkEnvironment.Create(host),
                cancellation.Token
            );

            var references = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement reference in route.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray())
            {
                references.Add(reference.GetProperty("FullPath").GetString()!);
            }
            using JsonDocument selectedProduct = await EvaluateAsync(host, product, productProperties);
            foreach (JsonElement reference in selectedProduct.RootElement
                .GetProperty("Items")
                .GetProperty("ProjectReference")
                .EnumerateArray()
            ) {
                if (!reference.TryGetProperty("PrivateAssets", out JsonElement privateAssets)
                    || string.IsNullOrEmpty(privateAssets.GetString())
                ) {
                    references.Add(reference.GetProperty("FullPath").GetString()!);
                }
            }
            Assert.NotEmpty(references);
            foreach (string reference in references)
            {
                using JsonDocument evaluated = await EvaluateAsync(host, reference, productProperties);
                string assets = evaluated.RootElement.GetProperty("Properties").GetProperty("ProjectAssetsFile").GetString()!;
                Assert.Equal(Path.GetFullPath(assets), m_paths.RequireContained(artifacts, assets));
                Assert.True(File.Exists(assets), $"The entry did not restore its selected reference owner: {assets}");
            }
        }
        finally
        {
            Directory.Delete(m_paths.RequireUnlinkedPath(owner, fixture), recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductRestoreAcceptsLargeInheritedProperties(bool inheritSolution)
    {
        string root = TestRepository.GetRoot(typeof(StaticGraphRestoreTests).Assembly);
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH")
                      ?? ToolchainEnvironment.ResolveExecutable("dotnet");
        IReadOnlyDictionary<string, string?> environment = m_dotNetSdkEnvironment.Create(host);
        string owner = Path.Combine(Path.GetTempPath(), "InnoStaticGraphRestoreTests");
        string fixture = m_paths.Resolve(owner, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string project = Path.Combine(root, "platforms", "WindowsX64", "editor", "Inno.Editor.WindowsX64", "Inno.Editor.WindowsX64.csproj");
        string driver = Path.Combine(fixture, "Restore.proj");
        var inheritedMetadata = new string('R', 65_536);
        try
        {
            await File.WriteAllTextAsync(driver, $"""
                <Project>
                  <Target Name="Verify">
                    <MSBuild Projects="{SecurityElement.Escape(project)}"
                             Targets="RestoreProductTargetGraph"
                             Properties="InnoRestoreFixtureMetadata={inheritedMetadata};SolutionPath={(inheritSolution ? SecurityElement.Escape(Path.Combine(root, "InnoEngine.sln")) : string.Empty)}"
                             BuildInParallel="false" />
                  </Target>
                </Project>
                """);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await new ToolchainEnvironment(allowParallelism: false).RunAsync(
                host,
                ["msbuild", driver, "-t:Verify", "-m:1", "-nodeReuse:false", "-nologo", "-v:minimal"],
                root,
                environment,
                cancellation.Token
            );
        }
        finally
        {
            Directory.Delete(m_paths.RequireUnlinkedPath(owner, fixture), recursive: true);
        }
    }

    private static async Task<JsonDocument> EvaluateAsync(
        string host,
        string project,
        IReadOnlyList<string> properties
    ) {
        var dotNetSdkEnvironment = new DotNetSdkEnvironment();
        var toolchainEnvironment = new ToolchainEnvironment();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        using var output = new StringWriter();
        using var error = new StringWriter();
        string query = "-getProperty:ProjectAssetsFile,InnoProductRestoreProject,InnoDevelopmentEditorProject,"
                       + "InnoNativeTarget,InnoToolTarget,InnoProductBuildProperties";
        await toolchainEnvironment.RunAsync(
            host,
            [
                "msbuild",
                project,
                "-nologo",
                .. properties,
                query,
                "-getItem:ProjectReference"
            ],
            Path.GetDirectoryName(project)!,
            dotNetSdkEnvironment.Create(host),
            output,
            error,
            cancellation.Token
        );
        return JsonDocument.Parse(output.ToString());
    }
}
