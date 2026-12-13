using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Core.IO;

namespace Inno.Build.Cli;

internal sealed class NativeDependenciesCommand
{
    private readonly NativeArtifactTransfer m_nativeArtifactTransfer = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly NativePlatformInputs m_nativePlatformInputs = new();
    private readonly ProductNativePreparation m_productNativePreparation = new();
    private readonly StandardBuildCaches m_standardBuildCaches = new();

    internal async Task RunAsync(
        BuildCommandContext request,
        BuildCommandLine options,
        CancellationToken cancellationToken
    ) {
        var atomicFile = new AtomicFile();
        string operation = options.Read("operation", "produce");
        if (operation == "import-cache")
        {
            await m_nativeArtifactTransfer.ImportAsync(request.root, options.Require("input"), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (operation == "export-cache")
        {
            await m_nativeArtifactTransfer.ExportAsync(
                request.root,
                options.Require("output"),
                cancellationToken: cancellationToken
            ).ConfigureAwait(false);
            return;
        }

        if (operation == "prepare-platform")
        {
            await m_nativePlatformInputs.PrepareAsync(
                this,
                request,
                options.Require("output"),
                options.Read("input", string.Empty),
                options.Require("configurations").Split(','),
                cancellationToken
            ).ConfigureAwait(false);
            return;
        }

        if (operation == "describe")
        {
            BuildPlatformContribution platform = request.distribution.platforms.SingleOrDefault(
                platform => platform.descriptor.id == request.target
            )
                ?? throw new NotSupportedException("No native dependency platform is registered for '" + request.target + "'.");
            atomicFile.WriteAllBytes(
                options.Require("output"),
                JsonSerializer.SerializeToUtf8Bytes(new
                {
                    target = platform.descriptor.id.value,
                    products = platform.nativeProducts.Keys.Order(StringComparer.Ordinal).ToArray()
                })
            );
            return;
        }

        NativeProductContribution product = request.distribution.ResolveNativeProduct(request.target.value, options.Require("product"));
        if (operation == "verify-bindings")
        {
            if (options.Read("native-dependencies", string.Empty).Length != 0)
            {
                throw new ArgumentException("Producer binding verification cannot consume a prebuilt selection.");
            }
            await VerifyBindingsAsync(request, product, request.configuration, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (operation is "select" or "evaluate")
        {
            string output = options.Require("output");
            try
            {
                IReadOnlyList<NativeDependencyAsset> assets = await m_nativeDependencyManifest.SelectAsync(
                    request.root,
                    options.Require("native-dependencies"),
                    request.target.value,
                    request.configuration.ToLowerInvariant(),
                    product.plan,
                    cancellationToken
                ).ConfigureAwait(false);
                byte[] result = operation == "select"
                                ? JsonSerializer.SerializeToUtf8Bytes(assets)
                                : JsonSerializer.SerializeToUtf8Bytes(new { matched = true, assets });
                atomicFile.WriteAllBytes(output, result);
            }
            catch (InvalidDataException failure) when (operation == "evaluate")
            {
                atomicFile.WriteAllBytes(
                    output,
                    JsonSerializer.SerializeToUtf8Bytes(new { matched = false, reason = failure.Message })
                );
            }
            return;
        }

        if (operation != "produce")
        {
            throw new ArgumentException("Unknown native dependency operation: " + operation);
        }
        if (options.Read("native-dependencies", string.Empty).Length != 0)
        {
            throw new ArgumentException("Dependency production cannot consume a prebuilt selection.");
        }
        _ = await ProduceAsync(request, product, request.configuration, options.Require("output"), cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string> ProduceAsync(
        BuildCommandContext request,
        NativeProductContribution product,
        string configuration,
        string output,
        CancellationToken cancellationToken
    ) {
        Stopwatch phase = Stopwatch.StartNew();
        Console.WriteLine(
            $"Native producer: {product.plan.productID}/{request.target.value}/{configuration}; resolving the explicit toolchain."
        );
        NativeBuildContext context = new NativeBuildContext(request.root, configuration.ToLowerInvariant()).WithBindingGenerator(
            request.distribution.ResolveBindingGenerator(request.target.value)
        );
        context = context.WithToolchain(
            await request.distribution
                .ResolveNativeToolchain(request.target.value)
                .ResolveAsync(context, request.composition.host, request.target.value, cancellationToken)
                .ConfigureAwait(false)
        );
        Report("toolchain");
        m_standardBuildCaches.CreateOwners(request.root, product.plan.steps.Select(static step => step.component).ToArray());
        string identity = await m_productNativePreparation.FreezeAsync(context, product.plan, cancellationToken).ConfigureAwait(false);
        Report("input-capture");
        using ProductNativeBuildResult products = await product.BuildAsync(context, cancellationToken).ConfigureAwait(false);
        Report("production");
        if (identity != await m_productNativePreparation.FreezeAsync(
            context.BeginInputVerification("dependency-export"),
            product.plan,
            cancellationToken
        ).ConfigureAwait(false)
        ) {
            throw new InvalidOperationException("Native producer inputs changed before export.");
        }
        Report("pre-export-verification");
        string selection = await m_nativeDependencyManifest.ExportAsync(
            context,
            product.plan,
            products,
            output,
            cancellationToken
        ).ConfigureAwait(false);
        Report("export");
        if (identity != await m_productNativePreparation.FreezeAsync(
            context.BeginInputVerification("dependency-export-complete"),
            product.plan,
            cancellationToken
        ).ConfigureAwait(false)
        ) {
            throw new InvalidOperationException("Native producer inputs changed during export.");
        }
        Report("closing-verification");
        Console.WriteLine("Native dependency selection: " + selection);
        Console.WriteLine($"Native processes: {context.statistics.nativeProcesses}; hashed bytes: {context.statistics.hashedBytes}.");

        return selection;

        void Report(string name)
        {
            Console.WriteLine(
                FormattableString.Invariant(
                    $"Native producer phase={name} seconds={phase.Elapsed.TotalSeconds:F3} nativeProcesses={context.statistics.nativeProcesses} hashedBytes={context.statistics.hashedBytes}"
                )
            );
            phase.Restart();
        }
    }

    internal static async Task VerifyBindingsAsync(
        BuildCommandContext request,
        NativeProductContribution product,
        string configuration,
        CancellationToken cancellationToken
    ) {
        IGrouping<string, ProductNativeBuildStep>[] steps = product.plan.steps
            .Where(static step => step.component.bindingDefinition is not null)
            .GroupBy(static step => step.component.nativeProject, StringComparer.Ordinal)
            .ToArray();
        if (steps.Length == 0)
        {
            return;
        }
        INativeBindingGenerator generator = request.distribution.ResolveBindingGenerator(request.target.value);
        NativeBuildContext bindingContext = new NativeBuildContext(
            request.root,
            configuration.ToLowerInvariant()
        ).WithBindingGenerator(generator);
        bindingContext = bindingContext.WithToolchain(
            await request.distribution.ResolveNativeToolchain(request.target.value)
                .ResolveAsync(bindingContext, request.composition.host, request.target.value, cancellationToken)
                .ConfigureAwait(false)
        );
        // Verify the exact target publications being released, with their product linkage/options.
        // Authored host descriptors contain the author's SDK paths and are not target package evidence.
        var bindingRequest = new NativeBindingGenerationRequest(
            steps.Select(static group => group.First().component),
            request.target.value,
            NativeBindingOutputMode.TargetArtifacts,
            checkOnly: true,
            componentOptions: steps.ToDictionary(
                static group => group.Key,
                static group => group.First().options,
                StringComparer.Ordinal
            )
        );
        using NativeBindingGenerationResult verified = await generator.GenerateAsync(
            bindingContext,
            bindingRequest,
            cancellationToken
        ).ConfigureAwait(false);
        Console.WriteLine(
            $"Verified target binding publications: {steps.Length}; native processes: {bindingContext.statistics.nativeProcesses}."
        );
    }
}
