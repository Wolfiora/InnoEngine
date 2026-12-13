using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using BGCS.Runtime;
using Xunit;
using Inno.Build.Toolchains;
using Inno.Testing.Source;

namespace Inno.Build.Integration.Tests;

public sealed class NuGetLoadedIdentityTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task SdkOutputScopesMatchTheActuallyLoadedRuntime(
        bool isolated,
        bool staleDefault
    ) => VerifyScopeAsync(isolated, staleDefault);

    [Fact]
    [Trait("ProcessIsolation", "Required")]
    public Task IsolatedHostRejectsARealLoadedPayloadMismatch()
        => VerifyScopeAsync(true, true);

    private static async Task VerifyScopeAsync(
        bool isolated,
        bool staleDefault
    ) {
        var dotNetSdkEnvironment = new DotNetSdkEnvironment();
        var toolchainEnvironment = new ToolchainEnvironment();
        string root = Path.Combine(Path.GetTempPath(), "InnoLoadedPackageIdentity", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string repository = TestRepository.GetRoot(typeof(NuGetLoadedIdentityTests).Assembly);
            string sdk = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? ToolchainEnvironment.ResolveExecutable("dotnet");
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            string version = (await toolchainEnvironment.CaptureOutputAsync(
                sdk,
                [
                    "msbuild",
                    Path.Combine(repository, "backends/Sdl3/native/Inno.Native.Sdl3/Inno.Native.Sdl3.csproj"),
                    "-nologo",
                    "-nr:false",
                    "-getProperty:InnoBgcsPackageVersion"
                ],
                repository,
                dotNetSdkEnvironment.Create(sdk),
                cancellation.Token
            )).Trim();
            string project = Path.Combine(root, "Consumer.csproj");
            new XDocument(
                new XElement(
                    "Project",
                    new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                    new XElement(
                        "PropertyGroup",
                        new XElement("TargetFramework", "net10.0"),
                        new XElement("LangVersion", "14.0"),
                        new XElement("ImplicitUsings", "disable")
                    ),
                    new XElement(
                        "ItemGroup",
                        new XElement(
                            "PackageReference",
                            new XAttribute("Include", "BGCS.Runtime"),
                            new XAttribute("Version", "[" + version + "]")
                        )
                    )
                )
            ).Save(project);
            string defaultAssets = Path.Combine(root, "obj", "project.assets.json");
            const string STALE = "unrelated stale default assets must never be consumed";
            if (staleDefault)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(defaultAssets)!);
                File.WriteAllText(defaultAssets, STALE);
            }
            string[] owner = isolated ? ["-p:ArtifactsPath=" + Path.Combine(root, "owned-output")] : [];
            string evaluated = await toolchainEnvironment.CaptureOutputAsync(
                sdk,
                ["msbuild", project, "-t:Restore", "-nologo", "-nr:false", "-v:quiet", "-getProperty:ProjectAssetsFile", .. owner],
                root,
                dotNetSdkEnvironment.Create(sdk),
                cancellation.Token
            );
            string assetsPath = evaluated.Trim();
            Assert.True(File.Exists(assetsPath), evaluated);
            if (isolated)
            {
                Assert.StartsWith(Path.Combine(root, "owned-output"), assetsPath, StringComparison.OrdinalIgnoreCase);
                if (staleDefault)
                {
                    Assert.Equal(STALE, File.ReadAllText(defaultAssets));
                }
                else
                {
                    Assert.False(File.Exists(defaultAssets));
                }
            }
            else
            {
                Assert.Equal(defaultAssets, assetsPath);
            }
            using JsonDocument assets = JsonDocument.Parse(File.ReadAllBytes(assetsPath));
            string library = "BGCS.Runtime/" + version;
            JsonElement package = assets.RootElement.GetProperty("libraries").GetProperty(library);
            string packageRoot = assets.RootElement.GetProperty("packageFolders")
                .EnumerateObject()
                .Select(folder => Path.Combine(folder.Name, package.GetProperty("path").GetString()!))
                .Single(Directory.Exists);
            JsonElement target = assets.RootElement.GetProperty("targets").EnumerateObject().Single().Value.GetProperty(library);
            string relative = target
                .GetProperty("runtime")
                .EnumerateObject()
                .Single(item => item.Name.EndsWith(".dll", StringComparison.Ordinal)).Name;
            string runtime = Path.Combine(packageRoot, relative);
            Assembly loaded = typeof(Utf8Codec).Assembly;
            LoadedPackageProbe.AssertLoadedContent(runtime, loaded);

            string mismatch = Path.Combine(root, "mismatched", "BGCS.Runtime.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(mismatch)!);
            File.WriteAllBytes(mismatch, File.ReadAllBytes(runtime));
            await using (var altered = new FileStream(mismatch, FileMode.Append, FileAccess.Write))
            {
                await altered.WriteAsync(new byte[] { 0x49, 0x4E, 0x4E, 0x4F }, cancellation.Token);
            }
            await RunLoadedMismatchProbeAsync(sdk, runtime, mismatch, root, cancellation.Token);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task RunLoadedMismatchProbeAsync(
        string sdk,
        string expected,
        string mismatch,
        string root,
        CancellationToken cancellationToken
    ) {
        var dotNetSdkEnvironment = new DotNetSdkEnvironment();
        var toolchainEnvironment = new ToolchainEnvironment();
        string output = await toolchainEnvironment.CaptureOutputAsync(
            sdk,
            [typeof(LoadedPackageProbe).Assembly.Location, expected, mismatch],
            root,
            dotNetSdkEnvironment.Create(sdk),
            cancellationToken
        );
        Assert.Equal(LoadedPackageProbe.VERIFIED, output.Trim());
    }
}
