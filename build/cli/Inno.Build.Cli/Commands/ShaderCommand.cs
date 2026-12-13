using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build;
using Inno.Build.Bindings;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx;
using Inno.Build.Toolchains.Bgfx.Shaders;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.IO;
using Inno.Rendering;

namespace Inno.Build.Cli;

internal sealed class ShaderCommand
{
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly StandardBuildCaches m_standardBuildCaches = new();
    private readonly StandardBuildDistribution.Factory m_standardBuildDistributionFactory = new();

    internal async Task RunAsync(
        BuildCommandContext request,
        BuildCommandLine options,
        CancellationToken cancellationToken
    ) {
        var graphicsApiParser = new GraphicsApiParser();

        string root = request.root;
        string configuration = request.configuration;
        BuildTargetID target = request.target;
        BuildTargetID toolsTarget = request.toolsTarget;
        BuildCompositionContext context = request.composition;
        BuildDistribution distribution = request.distribution;

        BgfxShaderTargetProfile platform = m_standardBuildDistributionFactory.Create(context).ResolveShaderTarget(target);
        if (!graphicsApiParser.TryParse(options.Require("renderer"), out GraphicsApi renderer))
        {
            throw new ArgumentException("The shader platform or rendering API is invalid.");
        }
        NativeBuildContext native = new NativeBuildContext(root, configuration.ToLowerInvariant())
            .WithBindingGenerator(distribution.ResolveBindingGenerator(toolsTarget.value));
        if (request.nativeDependencies.Length == 0)
        {
            native = native.WithToolchain(
                await distribution.ResolveNativeToolchain(toolsTarget.value)
                    .ResolveAsync(native, context.host, toolsTarget.value, cancellationToken)
                    .ConfigureAwait(false)
            );
        }
        NativeProductContribution contribution = distribution.ResolveNativeProduct(toolsTarget.value, "shader-tools");
        using ProductNativeBuildResult products = request.nativeDependencies.Length == 0
                                                  ? await contribution.BuildAsync(native, cancellationToken).ConfigureAwait(false)
                                                  : await m_nativeDependencyManifest.AcquireAsync(
                                                      root,
                                                      request.nativeDependencies,
                                                      toolsTarget.value,
                                                      configuration.ToLowerInvariant(),
                                                      contribution.plan,
                                                      cancellationToken
                                                  ).ConfigureAwait(false);
        NativeBuildProduct product = products.Single();
        string extension = context.host.services.executableExtension;
        Dictionary<BgfxTool, string> executables = Enum.GetValues<BgfxTool>().ToDictionary(
            static tool => tool,
            tool => product.files.Single(file => (
                Path.GetFileName(file) == tool.ToString().ToLowerInvariant()
                                          + extension
            ))
        );
        string includes = Path.GetDirectoryName(product.files.Single(file => Path.GetFileName(file) == "bgfx_shader.sh"))!;
        var inputs = new ShaderBuildInputs(options.Require("assets"), cancellationToken);
        using ProcessOwnedDirectory compilation = await m_standardBuildCaches.CreateShaderWorkspaceAsync(
            root,
            cancellationToken
        ).ConfigureAwait(false);
        var builder = new ShaderArtifactBuilder(inputs);
        builder.Compile(
            compilation,
            options.Require("shader"),
            platform,
            renderer,
            options.Require("output"),
            new ToolRunner(executables, includes, context.host.services.workspaces),
            cancellationToken
        );
        return;
    }
}
