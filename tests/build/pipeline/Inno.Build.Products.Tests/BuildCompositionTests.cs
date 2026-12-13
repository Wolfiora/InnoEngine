using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets.Pipeline;
using Inno.Build.Bindings;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Managed;
using Inno.Build.Products.Standard;
using Inno.Build.SupportPacks;
using Inno.Build.Toolchains;
using Inno.Core.Identity;
using Inno.Runtime;

namespace Inno.Build.Products.Tests;

public sealed class BuildCompositionTests
{
    private readonly StandardBuildDistribution.Factory m_standardBuildDistributionFactory = new();

    [Theory]
    [InlineData("windows-x64")]
    [InlineData("macos-arm64")]
    public void EditorAndStandaloneShaderToolsShareTheSameBindingFreeReleaseProducer(string target)
    {
        var context = new BuildCompositionContext(
            "explicit-sdk",
            Path.GetFullPath(Path.GetTempPath()),
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        BuildDistribution distribution = m_standardBuildDistributionFactory.Create(context).build;
        ProductNativeBuildPlan editorPlan = distribution.ResolveNativeProduct(target, "editor").plan;
        ProductNativeBuildPlan playerPlan = distribution.ResolveNativeProduct(target, "player").plan;
        Assert.Equal(playerPlan.steps.Select(static step => step.id).Append("bgfx-tools"), editorPlan.steps.Select(static step => step.id));
        ProductNativeBuildStep editor = Assert.Single(editorPlan.steps, static step => step.id == "bgfx-tools");
        ProductNativeBuildStep standalone = Assert.Single(distribution.ResolveNativeProduct(target, "shader-tools").plan.steps);
        Assert.Equal("release", editor.configuration);
        Assert.Equal(editor.configuration, standalone.configuration);
        Assert.Same(editor.component, standalone.component);
        Assert.Null(editor.component.bindingDefinition);
        Assert.Equal(editor.options.libraryKind, standalone.options.libraryKind);
        Assert.Equal(editor.options.cmakeArguments, standalone.options.cmakeArguments);
    }

    [Fact]
    public void EveryHostObtainsTheSameFrozenBuiltInDistribution()
    {
        var context = new BuildCompositionContext(
            "explicit-sdk",
            Path.GetFullPath(Path.GetTempPath()),
            new BuildHostDescriptor("Windows", "x64"),
            new BuildTargetID("windows-x64")
        );
        BuildDistribution editor = m_standardBuildDistributionFactory.Create(context).build;
        BuildDistribution cli = m_standardBuildDistributionFactory.Create(context).build;
        BuildDistribution msbuild = m_standardBuildDistributionFactory.Create(context).build;
        Assert.Equal(editor.availableTargets, cli.availableTargets);
        Assert.Equal(cli.availableTargets, msbuild.availableTargets);
        Assert.Equal(3, editor.availableTargets.Count);
        Assert.Equal(editor.managedDeployments.availableDeployments, msbuild.managedDeployments.availableDeployments);
        Assert.Equal(4, editor.managedDeployments.availableDeployments.Count);
        Assert.Equal(
            editor.ResolveNativeProduct("windows-x64", "editor").plan.steps.Select(static step => step.id),
            msbuild.ResolveNativeProduct("windows-x64", "editor").plan.steps.Select(static step => step.id)
        );
        Assert.Throws<NotSupportedException>(() => editor.ResolveNativeProduct("browser-wasm", "editor"));
        Assert.Throws<ArgumentException>(
            () => new BuildCompositionContext(
                "sdk",
                "relative",
                new BuildHostDescriptor("Windows", "x64"),
                new BuildTargetID("windows-x64")
            )
        );
    }

    [Fact]
    public void TargetsContributeDistinctImmutableProductClosuresWithoutChangingTheInvokingHost()
    {
        var first = new FixtureTarget(new BuildTargetID("fixture-a"));
        var second = new FixtureTarget(new BuildTargetID("fixture-b"));
        ProductNativeBuildPlan complete = BuildTestProducts.Player();
        var reduced = new ProductNativeBuildPlan("player", [complete.steps[0]]);
        NativeProductContribution[] products = [new NativeProductContribution(complete, new ComponentNativeProductExecutor())];
        var firstContribution = new BuildPlatformContribution(
            Descriptor(first),
            () => first,
            first,
            new FixtureToolchain(),
            nativeProducts: products
        );
        var secondContribution = new BuildPlatformContribution(
            Descriptor(second),
            () => second,
            second,
            new FixtureToolchain(),
            nativeProducts: [new NativeProductContribution(reduced, new ComponentNativeProductExecutor())]
        );
        var distribution = new BuildDistribution(
            [Game(firstContribution, first), Game(secondContribution, second)],
            [new FixtureCompiler()]
        );
        products[0] = null!;
        Assert.Same(complete, distribution.ResolveNativeProduct("fixture-a", "player").plan);
        Assert.Same(reduced, distribution.ResolveNativeProduct("fixture-b", "player").plan);
        Assert.Throws<NotSupportedException>(() => distribution.ResolveNativeProduct("fixture-a", "editor"));
        Assert.Throws<NotSupportedException>(() => distribution.ResolveNativeProduct("absent-target", "player"));
        Assert.Throws<ArgumentException>(
            () => new BuildPlatformContribution(
                Descriptor(first),
                () => first,
                first,
                new FixtureToolchain(),
                nativeProducts: [
                    new NativeProductContribution(complete, new ComponentNativeProductExecutor()),
                    new NativeProductContribution(reduced, new ComponentNativeProductExecutor())
                ]
            )
        );
    }

    [Fact]
    public void CustomTargetComposesAndRejectsInconsistentDefaultsBeforePublication()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoBuildCompositionTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Assets"));
        try
        {
            using EngineHost engine = new EngineHostBuilder()
                .UseMetadataSources(
                    new DotNetAssemblyCatalogSource(typeof(BuildCompositionTests).Assembly),
                    new ReflectionTypeCatalogSource(),
                    new ReflectionSerializationMetadataSource()
                )
                .Build();
            using var assets = new AssetPipeline(
                engine.modules,
                engine.types,
                engine.serialization,
                new IdentityAllocator(),
                engine.diagnostics,
                engine.logs,
                AssetPipelineOptions.Create(Path.Combine(root, "Assets"), Path.Combine(root, "Library")) with
                {
                    enableFileSystemWatcher = false
                }
            );
            var target = new FixtureTarget();
            BuildTargetFactory factory = () => target;
            GameBuildContribution[] platforms = [Contribution(target, factory)];
            var distribution = new BuildDistribution(platforms, [new FixtureCompiler()]);
            platforms[0] = null!;
            Assert.Same(target, Assert.Single(distribution.CreateBindings(assets, engine.serialization, engine.types)).packager);
            distribution.ValidateDeployment(target, target.defaultManagedDeployment);
            Assert.Throws<InvalidOperationException>(
                () => distribution.ValidateDeployment(target, new ManagedDeploymentID(ManagedDeploymentID.CORE_CLR))
            );
            Assert.Throws<ArgumentException>(() => new BuildPlatformContribution(
                Descriptor(target),
                factory,
                new FixtureTarget(new BuildTargetID("different")),
                new FixtureToolchain()
            ));
            var invalid = new BuildDistribution([Contribution(target, () =>
                new FixtureTarget(new BuildTargetID("different")))], [new FixtureCompiler()]);
            Assert.Throws<InvalidOperationException>(() => invalid.CreateBindings(assets, engine.serialization, engine.types));
            var unsupported = new BuildDistribution([Contribution(target, factory)], [new FixtureCompiler("wrong-rid")]);
            Assert.Throws<InvalidOperationException>(() => unsupported.CreateBindings(assets, engine.serialization, engine.types));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DistributionRejectsAmbiguousOrIncompleteRegistrationSets()
    {
        var target = new FixtureTarget();
        BuildTargetFactory factory = () => target;
        Assert.Throws<ArgumentException>(() => new BuildDistribution([], [new FixtureCompiler()]));
        Assert.Throws<ArgumentException>(
            () => new BuildDistribution([Contribution(target, factory), Contribution(target, factory)], [new FixtureCompiler()])
        );
        Assert.Throws<ArgumentException>(() => new BuildDistribution([Contribution(target, factory), null!], [new FixtureCompiler()]));
    }

    private static PlatformTargetDescriptor Descriptor(FixtureTarget target)
        => new(target.id, "Fixture", "fixture-cpu", "fixture-abi", target.runtimeIdentifier, supportsEditor: false);

    private static GameBuildContribution Contribution(
        FixtureTarget target,
        BuildTargetFactory factory
    ) => Game(new BuildPlatformContribution(Descriptor(target), factory, target, new FixtureToolchain()), target);

    private static GameBuildContribution Game(
        BuildPlatformContribution platform,
        FixtureTarget compiler
    ) => new(platform, (
        assets,
        serialization,
        types
    ) => compiler);

    private sealed class FixtureToolchain : INativeToolchainProvider
    {
        public ValueTask<NativeToolchainSelection> ResolveAsync(
            NativeBuildContext context,
            BuildHostDescriptor host,
            string targetID,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("Composition must not resolve an SDK.");
    }

    private sealed class FixtureCompiler(string runtimeIdentifier = "fixture-rid") : IManagedDeploymentCompiler
    {
        public ManagedDeploymentID id => new("fixture-managed");

        public ManagedDeploymentCapabilities capabilities { get; } = new(
            [runtimeIdentifier],
            dynamicCode: false,
            aheadOfTime: true,
            nativeStaticLinking: true
        );

        public ValueTask<ManagedDeploymentResult> CompileAsync(
            ManagedDeploymentRequest request,
            CancellationToken cancellationToken = default
        ) => throw new InvalidOperationException("Composition must not start publication.");
    }

    private sealed class FixtureTarget(BuildTargetID? identity = null) : IGameBuildTarget, IPlayerSupportPackSource, IGameContentCompiler
    {
        public BuildTargetID id { get; } = identity ?? new BuildTargetID("fixture-platform");
        public BuildTargetID target => id;
        public ManagedDeploymentID defaultManagedDeployment => new("fixture-managed");
        public string runtimeIdentifier => "fixture-rid";
        public string displayName => "Fixture";

        public void Validate(string directory) => throw new InvalidOperationException("Composition must not read a pack.");

        public ValueTask<PlayerSupportPackPlan> CreatePlanAsync(
            PlayerSupportPackPlanningContext context,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("Composition must not prepare a pack.");

        public ValueTask CompileAsync(
            GameBuildContentContext context,
            CancellationToken cancellationToken = default
        ) => throw new InvalidOperationException("Composition must not compile content.");

        public ValueTask<string> PackageAsync(
            GameBuildPackageContext context,
            CancellationToken cancellationToken = default
        ) => throw new InvalidOperationException("Composition must not package content.");
    }
}
