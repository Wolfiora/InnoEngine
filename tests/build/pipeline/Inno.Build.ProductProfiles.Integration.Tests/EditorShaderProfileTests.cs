using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Core.IO;
using Inno.Testing.Source;

namespace Inno.Build.ProductProfiles.Integration.Tests;

public sealed class EditorShaderProfileTests
{
    private readonly DotNetSdkEnvironment m_dotNetSdkEnvironment = new();
    private readonly ToolchainEnvironment m_toolchainEnvironment = new();

    private readonly ProcessDirectoryStore m_directories = new();

    [Fact]
    public async Task SdkAddedReferencesRetainTheProductTargetAndShaderProfile()
    {
        string root = TestRepository.GetRoot(typeof(EditorShaderProfileTests).Assembly);
        string platform = OperatingSystem.IsWindows() ? "WindowsX64" : "MacOSArm64";
        string target = OperatingSystem.IsWindows() ? "windows-x64" : "macos-arm64";
        string profile = Path.Combine(root, "platforms", platform, "build", "Inno.Build." + platform, "EditorProduct.props");
        string backend = Path.Combine(
            root,
            "backends",
            "Sdl3",
            "runtime",
            "Inno.Adapter.Platform.Sdl3",
            "Inno.Adapter.Platform.Sdl3.csproj"
        );
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? m_toolchainEnvironment.ResolveExecutable("dotnet");
        using ProcessOwnedDirectory outputs = await m_directories.CreateAsync(
            Path.Combine(Path.GetTempPath(), "InnoShaderReferenceTests")
        );
        string configuration = typeof(EditorShaderProfileTests)
            .Assembly
            .GetCustomAttribute<AssemblyConfigurationAttribute>()!
            .Configuration;
        string[] buildProperties =
        [
            "-p:InnoProductBuildProperties=" + profile,
            "-p:InnoNativeTarget=" + target,
            "-p:InnoToolTarget=" + target,
            "-p:Configuration=" + configuration,
            "-p:ArtifactsPath=" + outputs.directory
        ];
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await m_toolchainEnvironment.RunAsync(
            host,
            ["restore", backend, "--disable-build-servers", "-m:1", "-nr:false", ..buildProperties],
            root,
            m_dotNetSdkEnvironment.Create(host),
            cancellation.Token
        );
        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            host,
            [
                "msbuild",
                backend,
                "-nologo",
                "-nodeReuse:false",
                "-t:IncludeTransitiveProjectReferences",
                "-getItem:ProjectReference",
                ..buildProperties
            ],
            root,
            m_dotNetSdkEnvironment.Create(host),
            cancellation.Token
        );
        using JsonDocument document = JsonDocument.Parse(output);
        JsonElement references = document.RootElement.GetProperty("Items").GetProperty("ProjectReference");
        Assert.Contains(references.EnumerateArray(), reference => reference.GetProperty("Filename").GetString() == "Inno.Native.Sdl3");
        Assert.DoesNotContain(references.EnumerateArray(), reference => reference.GetProperty("Filename").GetString() == "BGCS.Runtime");
        Assert.All(
            references.EnumerateArray().Where(reference => (
                !reference.TryGetProperty("OutputItemType", out JsonElement kind) || kind.GetString() != "Analyzer"
            )),
            reference =>
        {
            string properties = reference.GetProperty("AdditionalProperties").GetString()!;
            Assert.Contains("InnoNativeTarget=" + target, properties);
            Assert.Contains("InnoProductBuildProperties=" + profile, properties);
        }
        );
        Assert.All(
            references.EnumerateArray().Where(reference => (
                reference.TryGetProperty("OutputItemType", out JsonElement kind) && kind.GetString() == "Analyzer"
            )),
            reference =>
        {
            Assert.Equal("all", reference.GetProperty("PrivateAssets").GetString());
            string removed = reference.GetProperty("GlobalPropertiesToRemove").GetString()!;
            Assert.Contains("InnoNativeTarget", removed);
            Assert.Contains("InnoProductBuildProperties", removed);
            Assert.Contains("RuntimeIdentifier", removed);
        }
        );
    }

    [Theory]
    [InlineData("WindowsX64", "windows-x64", 4)]
    [InlineData("MacOSArm64", "macos-arm64", 3)]
    [InlineData("BrowserWasm32", "browser-wasm", 1)]
    public async Task SharedCompositionShadersConsumeExplicitProductFacts(
        string platform,
        string shaderPlatform,
        int apiCount
    ) {
        string root = TestRepository.GetRoot(typeof(EditorShaderProfileTests).Assembly);
        string profile = Path.Combine(root, "platforms", platform, "build", "Inno.Build." + platform, "ProductBuild.props");
        string backend = Path.Combine(
            root,
            "backends",
            "Bgfx",
            "runtime",
            "Inno.Adapter.Rendering.Bgfx",
            "Inno.Adapter.Rendering.Bgfx.csproj"
        );
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? m_toolchainEnvironment.ResolveExecutable("dotnet");
        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            host,
            [
                "msbuild",
                backend,
                "-nologo",
                "-nodeReuse:false",
                "-getProperty:InnoBgfxShaderTarget",
                "-getItem:_CompositionShaderApi",
                "-p:InnoProductBuildProperties=" + profile,
                "-p:InnoNativeTarget=fixture-new-cpu"
            ],
            root,
            m_dotNetSdkEnvironment.Create(host),
            CancellationToken.None
        );
        using JsonDocument document = JsonDocument.Parse(output);
        Assert.Equal(
            shaderPlatform,
            document.RootElement.GetProperty("Properties")
                .GetProperty("InnoBgfxShaderTarget")
                .GetString()
        );
        Assert.Equal(apiCount, document.RootElement.GetProperty("Items").GetProperty("_CompositionShaderApi").GetArrayLength());
    }

    [Theory]
    [InlineData("WindowsX64", "windows-x64", "fixture-new-cpu", 4)]
    [InlineData("MacOSArm64", "macos-arm64", "fixture-new-cpu", 3)]
    public async Task BackendConsumesAProductProfileWithoutSelectingAKnownNativeTarget(
        string platform,
        string shaderPlatform,
        string nativeTarget,
        int apiCount
    ) {
        string root = TestRepository.GetRoot(typeof(EditorShaderProfileTests).Assembly);
        string profile = Path.Combine(root, "platforms", platform, "build", "Inno.Build." + platform, "EditorProduct.props");
        string backend = Path.Combine(
            root,
            "backends",
            "Bgfx",
            "runtime",
            "Inno.Adapter.Rendering.Bgfx",
            "Inno.Adapter.Rendering.Bgfx.csproj"
        );
        string host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? m_toolchainEnvironment.ResolveExecutable("dotnet");
        string output = await m_toolchainEnvironment.CaptureOutputAsync(
            host,
            [
                "msbuild",
                backend,
                "-nologo",
                "-nodeReuse:false",
                "-getProperty:InnoBgfxShaderTarget",
                "-getItem:_CompositionShaderApi,ProjectReference",
                "-p:InnoProductBuildProperties=" + profile,
                "-p:InnoNativeTarget=" + nativeTarget
            ],
            root,
            m_dotNetSdkEnvironment.Create(host),
            CancellationToken.None
        );
        using JsonDocument document = JsonDocument.Parse(output);
        Assert.Equal(
            shaderPlatform,
            document.RootElement.GetProperty("Properties")
                .GetProperty("InnoBgfxShaderTarget")
                .GetString()
        );
        JsonElement items = document.RootElement.GetProperty("Items");
        Assert.Equal(apiCount, items.GetProperty("_CompositionShaderApi").GetArrayLength());
        Assert.All(
            items.GetProperty("ProjectReference")
                .EnumerateArray()
                .Where(reference => (
                    !reference.TryGetProperty("OutputItemType", out JsonElement kind)
                    || kind.GetString() != "Analyzer"
                )),
            reference =>
        Assert.Contains(
            "InnoProductBuildProperties=" + profile,
            reference.GetProperty("AdditionalProperties").GetString()
        )
        );
    }

    [Fact]
    public async Task FrozenProductSourcesKeepTheExplicitOfflineToolOwner()
    {
        string root = TestRepository.GetRoot(typeof(EditorShaderProfileTests).Assembly);
        string backend = Path.Combine(
            root,
            "backends",
            "Bgfx",
            "runtime",
            "Inno.Adapter.Rendering.Bgfx",
            "Inno.Adapter.Rendering.Bgfx.csproj"
        );
        string host = m_toolchainEnvironment.ResolveExecutable("dotnet");
        string selectedOwner = Path.Combine(root, "artifacts", "fixture-tool-source-owner");
        string selected = await m_toolchainEnvironment.CaptureOutputAsync(
            host,
            [
                "msbuild",
                backend,
                "-nologo",
                "-nodeReuse:false",
                "-p:DesignTimeBuild=true",
                "-p:InnoShaderToolSourceRoot=" + selectedOwner,
                "-getProperty:InnoShaderToolSourceRoot"
            ],
            root,
            m_dotNetSdkEnvironment.Create(host),
            CancellationToken.None
        );
        Assert.Equal(selectedOwner, selected.Trim());
    }
}
