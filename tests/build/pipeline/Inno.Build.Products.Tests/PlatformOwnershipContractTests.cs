using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Sdk;
using Inno.Build.Bindings;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.MacOSArm64;
using Inno.Build.Products.Standard;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Build.WindowsX64;
using Inno.Integration.BrowserWasm32.Bgfx;
using Inno.Testing.Source;

namespace Inno.Build.Products.Tests;

public sealed class PlatformOwnershipContractTests
{
    private readonly StandardBuildDistribution.Factory m_standardBuildDistributionFactory = new();

    [Fact]
    public void HostedTargetsCoverTheDistributionAndDeclareOneProducerHost()
    {
        string root = TestRepository.GetRoot(typeof(PlatformOwnershipContractTests).Assembly);
        using JsonDocument packages = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, ".github", "native-targets.json")));
        using JsonDocument hosts = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, ".github", "validation-hosts.json")));
        JsonElement[] targets = packages.RootElement.EnumerateArray().ToArray();
        Dictionary<string, JsonElement> runners = hosts.RootElement
            .EnumerateArray()
            .ToDictionary(host => host.GetProperty("runner").GetString()!);
        BuildDistribution distribution = BuildTestProducts.Distribution();
        Assert.Equal(
            distribution.availableTargets.Select(id => id.value),
            targets.Select(target => target.GetProperty("target").GetString()).Order(StringComparer.Ordinal)
        );
        Assert.All(targets, target =>
        {
            string runner = target.GetProperty("runner").GetString()!;
            string host = runners[runner].GetProperty("target").GetString()!;
            Assert.Single(
                targets.Where(candidate => (
                    candidate.GetProperty("target").GetString() == host
                    && candidate.GetProperty("runner").GetString() == runner
                ))
            );
            Assert.NotEmpty(target.GetProperty("configurations").EnumerateArray());
        });
    }

    [Theory]
    [InlineData("windows-x64")]
    [InlineData("macos-arm64")]
    public void SharedBackendSourcesKeepDistinctRuntimeBindingAndOfflineToolOwners(string target)
    {
        ProductNativeBuildPlan editor = BuildTestProducts.Distribution().ResolveNativeProduct(target, "editor").plan;
        NativeComponentDescriptor runtime = editor.steps.Single(static step => step.id == "bgfx").component;
        NativeComponentDescriptor tools = editor.steps.Single(static step => step.id == "bgfx-tools").component;
        Assert.Equal(runtime.nativeProject, tools.nativeProject);
        Assert.NotEqual(runtime.id, tools.id);
        Assert.NotNull(runtime.bindingDefinition);
        Assert.Null(tools.bindingDefinition);
        Assert.Single(
            editor.steps.Where(step => (
                step.component.id == runtime.id
                && step.component.nativeProject == runtime.nativeProject
            ))
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealPlatformPreflightRejectsUnavailableSdkOrHostWithoutCreatingOutput(bool unsupportedHost)
    {
        string output = Path.Combine(Path.GetTempPath(), "InnoPlatformPreflight", Guid.NewGuid().ToString("N"));
        string sdk = Path.Combine(output, "unavailable-dotnet.exe");
        BuildHostDescriptor host = unsupportedHost
                                   ? new BuildHostDescriptor("MacOS", "arm64")
                                   : new BuildHostDescriptor("Windows", "x64");
        var source = new WindowsX64PlayerSupportPackSource(
            BuildTestProducts.Distribution().ResolveNativeProduct("windows-x64", "player"),
            host,
            sdk,
            BuildTestProducts.Distribution().ResolveBindingGenerator("windows-x64"),
            new WindowsX64SupportPackValidator()
        );
        var publisher = new PlayerSupportPackPublisher([source]);

        if (unsupportedHost)
        {
            await Assert.ThrowsAsync<PlatformNotSupportedException>(() => publisher.PublishAsync(
                TestRepository.GetRoot(typeof(PlatformOwnershipContractTests).Assembly),
                output,
                new BuildTargetID("windows-x64"),
                sdk
            ).AsTask());
        }
        else
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => publisher.PublishAsync(
                TestRepository.GetRoot(typeof(PlatformOwnershipContractTests).Assembly),
                output,
                new BuildTargetID("windows-x64"),
                sdk
            ).AsTask());
        }

        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public void StaticComponentsHaveOneAggregateOwnerAndNoUnusedStandaloneProducer()
    {
        ProductNativeBuildPlan plan = BuildTestProducts.StaticPlayer();

        Assert.All(plan.steps, static step =>
        {
            Assert.Null(step.build);
            Assert.NotNull(step.component.staticBuild);
        });
        Assert.Throws<ArgumentException>(() => new ProductNativeBuildStep(
            "fixture",
            Step("fixture", []).component,
            new NativeComponentBuildOptions(NativeLibraryKind.Static),
            [],
            null,
            null,
            static (
                relative,
                target
            ) => relative
        ));
    }

    [Fact]
    public void StandardShaderTargetIsIndependentOfTheOfflineToolTarget()
    {
        var context = new BuildCompositionContext(
            "unresolved-sdk",
            Path.GetFullPath(Path.GetTempPath()),
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        StandardBuildDistribution distribution = m_standardBuildDistributionFactory.Create(context);

        var browser = new BrowserWasm32BgfxShaderProfiles();
        var target = new BuildTargetID("browser-wasm");
        BgfxShaderTargetProfile profile = distribution.ResolveShaderTarget(target);
        Assert.Equal(browser.target.id, profile.id);
        Assert.Same(profile, distribution.ResolveShaderTarget(target));
        Assert.Throws<NotSupportedException>(() => distribution.build.ResolveNativeProduct("linux-arm64", "shader-tools"));
        Assert.Throws<NotSupportedException>(() => distribution.ResolveShaderTarget(new BuildTargetID("unregistered-target")));
        Assert.Throws<NotSupportedException>(() => distribution.build.ResolveNativeProduct("browser-wasm", "shader-tools"));
    }

    [Fact]
    public void DistributionDoesNotDeriveProductTargetsFromTheToolHost()
    {
        var windows = new BuildCompositionContext(
            "unresolved-sdk",
            Path.GetFullPath(Path.GetTempPath()),
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        var apple = new BuildCompositionContext(
            "unresolved-sdk",
            Path.GetFullPath(Path.GetTempPath()),
            new BuildHostDescriptor("MacOS", "arm64"),
            new BuildTargetID("macos-arm64")
        );
        BuildDistribution first = m_standardBuildDistributionFactory.Create(windows).build;
        BuildDistribution second = m_standardBuildDistributionFactory.Create(apple).build;

        Assert.Equal(first.availableTargets, second.availableTargets);
        Assert.Contains(new BuildTargetID("browser-wasm"), first.availableTargets);
        ProductNativeBuildPlan browser = first.ResolveNativeProduct("browser-wasm", "player").plan;
        Assert.Equal(
            browser.steps.Select(static step => step.component.id),
            second.ResolveNativeProduct("browser-wasm", "player").plan.steps.Select(static step => step.component.id)
        );
        Assert.All(browser.steps, static step =>
        {
            Assert.Equal(NativeLibraryKind.Static, step.options.libraryKind);
            Assert.Null(step.build);
            Assert.NotNull(step.component.staticBuild);
        });
        Assert.Throws<NotSupportedException>(() => first.ResolveNativeProduct("browser-wasm", "editor"));
        Assert.DoesNotContain(new BuildTargetID("desktop"), first.availableTargets);
        Assert.DoesNotContain(new BuildTargetID("linux-x64"), first.availableTargets);
        Assert.Throws<NotSupportedException>(() => first.ResolveNativeToolchain("linux-x64"));
        Assert.Throws<NotSupportedException>(() => first.ResolveNativeToolchain("fixture-unregistered"));
        var windowsModule = new WindowsX64BuildModule();
        var macModule = new MacOSArm64BuildModule();
        Assert.Equal("x64", windowsModule.target.architecture);
        Assert.Equal("arm64", macModule.target.architecture);
    }

    [Theory]
    [InlineData("MacOS", "arm64", "windows-x64")]
    [InlineData("Windows", "x64", "macos-arm64")]
    [InlineData("Windows", "arm64", "windows-x64")]
    public async Task UnsupportedHostAndTargetFailBeforeResolvingAnSdkOrCreatingArtifacts(
        string system,
        string architecture,
        string target
    ) {
        string root = Path.Combine(Path.GetTempPath(), "InnoPlatformPreflight", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "InnoEngine.sln"), string.Empty);
        try
        {
            var context = new NativeBuildContext(root, "debug");
            var host = new BuildHostDescriptor(system, architecture);
            INativeToolchainProvider provider = target == "macos-arm64"
                                                ? new MacOSArm64NativeToolchainProvider("deliberately-unavailable-sdk")
                                                : new WindowsX64NativeToolchainProvider("deliberately-unavailable-sdk");

            await Assert.ThrowsAsync<PlatformNotSupportedException>(() =>
                provider.ResolveAsync(context, host, target, CancellationToken.None).AsTask());
            Assert.False(Directory.Exists(Path.Combine(root, "artifacts")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ProductClosureFreezesOrderAndRejectsDuplicateOrUnfulfilledDependencies()
    {
        ProductNativeBuildStep first = Step("first", []);
        ProductNativeBuildStep second = Step("second", ["first"]);
        ProductNativeBuildStep[] declarations = [first, second];
        var plan = new ProductNativeBuildPlan("fixture-product", declarations);
        declarations[0] = second;

        Assert.Same(first, plan.steps[0]);
        Assert.Same(second, plan.steps[1]);
        Assert.Throws<ArgumentException>(() => new ProductNativeBuildPlan("fixture-product", []));
        Assert.Throws<ArgumentException>(() => new ProductNativeBuildPlan("fixture-product", [first, first]));
        Assert.Throws<ArgumentException>(() => new ProductNativeBuildPlan("fixture-product", [second, first]));
    }

    [Fact]
    public async Task UnselectedToolchainAndCancellationNeverRunAComponentProducer()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoPlatformPreflight", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "InnoEngine.sln"), string.Empty);
        try
        {
            var context = new NativeBuildContext(root, "debug");
            var plan = new ProductNativeBuildPlan("fixture-product", [Step("first", [])]);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => new ComponentNativeProductExecutor().BuildAsync(context, plan, CancellationToken.None)
            );
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => new ComponentNativeProductExecutor().BuildAsync(context, plan, cancellation.Token)
            );
            Assert.False(Directory.Exists(Path.Combine(root, "artifacts")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ProductNativeBuildStep Step(
        string id,
        string[] dependencies
    ) => new(
        id,
        new NativeComponentDescriptor(
            id,
            "backends/Fixture/native/Inno.Native.Fixture/Inno.Native.Fixture.csproj",
            "backends/Fixture/build/Inno.Build.Toolchains.Fixture/Inno.Build.Toolchains.Fixture.csproj"
        ),
        new NativeComponentBuildOptions(NativeLibraryKind.Shared),
        dependencies,
        static (
            context,
            completed,
            cancellation
        ) => throw new XunitException("Preflight must not execute a component producer."),
        static context => throw new XunitException("Preflight must reject missing tools before source declaration."),
        static (
            relative,
            target
        ) => relative
    );
}
