using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;

namespace Inno.Build.Cli;

internal sealed class SupportBuildCommand
{
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly StandardBuildCaches m_standardBuildCaches = new();

    internal async Task RunAsync(
        BuildCommandContext request,
        BuildCommandLine options,
        CancellationToken cancellationToken
    ) {
        string productID = options.Read("product", "editor");
        if (productID is not ("editor" or "player"))
        {
            throw new ArgumentException("Support preparation requires product 'editor' or 'player'.");
        }
        NativeProductContribution product = request.distribution.ResolveNativeProduct(request.target.value, productID);
        if (request.nativeDependencies.Length != 0)
        {
            using ProductNativeBuildResult imported = await m_nativeDependencyManifest.AcquireAsync(
                request.root,
                request.nativeDependencies,
                request.target.value,
                request.configuration.ToLowerInvariant(),
                product.plan,
                cancellationToken
            ).ConfigureAwait(false);
            Console.WriteLine($"Consumed {productID} support for {request.target}: {imported.Count} artifacts; native processes: 0.");
            return;
        }
        var context = new NativeBuildContext(request.root, request.configuration.ToLowerInvariant());
        context = context.WithBindingGenerator(request.distribution.ResolveBindingGenerator(request.target.value));
        NativeToolchainSelection toolchain = await request.distribution.ResolveNativeToolchain(request.target.value)
            .ResolveAsync(context, request.composition.host, request.target.value, cancellationToken)
            .ConfigureAwait(false);
        context = context.WithToolchain(toolchain);
        m_standardBuildCaches.CreateOwners(context.engineRoot, product.plan.steps.Select(static step => step.component).ToArray());
        using ProductNativeBuildResult products = await product.BuildAsync(context, cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"Prepared {productID} support for {request.target}: {products.Count} artifacts.");
        Console.WriteLine(
            $"Native processes: {context.statistics.nativeProcesses}; binding generations: {context.statistics.bindingGenerations}."
        );
    }
}
