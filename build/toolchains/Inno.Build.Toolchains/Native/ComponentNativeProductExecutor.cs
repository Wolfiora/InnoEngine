using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Build.Toolchains;

/// <summary>
/// Executes portable component producers in their declared dependency order.
/// </summary>
public sealed class ComponentNativeProductExecutor : INativeProductExecutor
{
    private readonly NativeBindingPreparation m_nativeBindingPreparation = new();
    private readonly ProductNativeCacheLookup m_productNativeCacheLookup = new();

    /// <inheritdoc/>
    public async Task<ProductNativeBuildResult> BuildAsync(
        NativeBuildContext context,
        ProductNativeBuildPlan plan,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.steps.Any(static step => step.build is null))
        {
            throw new NotSupportedException("This closure requires its platform's static aggregate executor.");
        }
        NativeToolchainSelection toolchain = context.RequireToolchain();
        plan.CreateRecipes(context);
        NativeBindingGenerationResult bindings = await m_nativeBindingPreparation.PrepareAsync(
            context,
            plan.steps.Select(static step => step.component).ToArray(),
            plan.steps.Where(static step => step.component.bindingDefinition is not null)
                .GroupBy(static step => step.component.nativeProject, StringComparer.Ordinal)
                .ToDictionary(static group => group.Key, static group => group.First().options, StringComparer.Ordinal),
            cancellationToken
        ).ConfigureAwait(false);
        var completed = new Dictionary<string, NativeBuildProduct>(StringComparer.Ordinal);
        var borrowed = new ReadOnlyDictionary<string, NativeBuildProduct>(completed);
        try
        {
            context = context.WithBindings(bindings);
            if (await m_productNativeCacheLookup.TryAcquireAsync(context, plan.steps, cancellationToken).ConfigureAwait(false)
                is IReadOnlyList<NativeBuildProduct> cached
            ) {
                return new ProductNativeBuildResult(cached, bindings);
            }
            foreach (ProductNativeBuildStep step in plan.steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                NativeBuildContext configured = step.configuration is string configuration
                                                ? context.WithConfiguration(configuration)
                                                : context;
                NativeBuildProduct product = await step.build!(
                    configured.WithComponentOptions(step.component, step.options),
                    borrowed,
                    cancellationToken
                ).ConfigureAwait(false);
                if (product.component != step.id || product.targetID != toolchain.targetID)
                {
                    product.Dispose();
                    throw new InvalidOperationException($"Native step '{step.id}' returned a foreign component or target.");
                }
                completed.Add(step.id, product);
            }
            return new ProductNativeBuildResult(plan.steps.Select(step => completed[step.id]), bindings);
        }
        catch (Exception buildFailure)
        {
            try
            {
                using var incomplete = new ProductNativeBuildResult(completed.Values, bindings);
            }
            catch (Exception releaseFailure)
            {
                throw new AggregateException(
                    "Native preparation failed and reading ownership could not be completely released.",
                    buildFailure,
                    releaseFailure
                );
            }
            throw;
        }
    }
}
