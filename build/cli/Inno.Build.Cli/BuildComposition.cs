using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.Settings;
using Inno.Plugins.Authoring;
using Inno.Runtime;
using Inno.Scripting.Compiler;

namespace Inno.Build.Cli;

internal sealed class BuildComposition
{
#if DEBUG
    private const string HOST_CONFIGURATION = "debug";
#else
    private const string HOST_CONFIGURATION = "release";
#endif
    private readonly BuildPipelineFactory m_buildPipelineFactory = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly StandardBuildDistribution.Factory m_standardBuildDistributionFactory = new();

    internal async Task<ProductNativeBuildResult> PrepareNativeAsync(
        BuildCompositionContext context,
        string engineRoot,
        string? nativeDependencies = null,
        CancellationToken cancellationToken = default
    ) {
        BuildDistribution distribution = m_standardBuildDistributionFactory.Create(context).build;
        NativeProductContribution contribution = distribution.ResolveNativeProduct(context.toolsTarget.value, "shader-tools");
        if (nativeDependencies is not null)
        {
            return await m_nativeDependencyManifest.AcquireAsync(
                engineRoot,
                nativeDependencies,
                context.toolsTarget.value,
                HOST_CONFIGURATION,
                contribution.plan,
                cancellationToken
            ).ConfigureAwait(false);
        }
        NativeBuildContext nativeContext = new NativeBuildContext(engineRoot, HOST_CONFIGURATION).WithBindingGenerator(
            m_standardBuildDistributionFactory.Create(context).build.ResolveBindingGenerator(context.toolsTarget.value)
        );
        INativeToolchainProvider provider = m_standardBuildDistributionFactory.Create(context).build
            .ResolveNativeToolchain(context.toolsTarget.value);
        nativeContext = nativeContext.WithToolchain(
            await provider.ResolveAsync(
                nativeContext,
                context.host,
                context.toolsTarget.value,
                cancellationToken
            ).ConfigureAwait(false)
        );
        return await contribution.BuildAsync(nativeContext, cancellationToken).ConfigureAwait(false);
    }

    internal BuildPipeline CreatePipeline(
        BuildCompositionContext context,
        EngineHost engine,
        AssetPipeline assets,
        PluginEnvironment plugins,
        ProjectSettingsStore settings,
        ScriptCompiler compiler,
        string supportPackRoot,
        ToolRunner tools
    ) => m_buildPipelineFactory.Create(
        context,
        m_standardBuildDistributionFactory.Create(context, tools).build,
        engine,
        assets,
        plugins,
        settings,
        compiler,
        supportPackRoot
    );
}
