using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using Inno.Build;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Core.IO;

using BuildTask = Microsoft.Build.Utilities.Task;

namespace Inno.Build.Tasks;

/// <summary>
/// Connects explicit product builds and publication to their target-native closure and exact deployment.
/// </summary>
public sealed class PrepareProductNativeTask : BuildTask, ICancelableTask
{
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly ProductNativeDeployment m_productNativeDeployment = new();
    private readonly ProductNativePreparation m_productNativePreparation = new();
    private readonly StandardBuildCaches m_standardBuildCaches = new();
    private readonly StandardBuildEnvironment m_standardBuildEnvironment = new();
    private readonly object m_gate = new();
    private CancellationTokenSource? m_cancellation;
    private bool m_canceled;

    /// <summary>
    /// Gets or sets the source checkout containing the unified native toolchains.
    /// </summary>
    [Required]
    public string EngineRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the managed application directory receiving the complete native deployment.
    /// </summary>
    [Required]
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the exact product identity whose component closure must be prepared.
    /// </summary>
    [Required]
    public string ProductId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the explicitly declared product target, independent of the task execution machine.
    /// </summary>
    [Required]
    public string TargetId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the debug or release configuration used by the managed application.
    /// </summary>
    public string Configuration { get; set; } = "release";

    /// <summary>
    /// Gets or sets an optional operation-owned selection consumed by the subsequent managed project closure.
    /// </summary>
    public string BindingSelectionOutputPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the managed build's frozen selection that publication must preserve before deployment.
    /// An empty value denotes initial preparation without a preceding managed compilation.
    /// </summary>
    public string BindingSelectionInputPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the exact dependency selection; a nonempty value forbids source production.
    /// </summary>
    public string NativeDependencyManifestPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets the immutable offline tools selected by this source product, when requested for the same target.
    /// </summary>
    [Output]
    public string SelectedShaderTools { get; private set; } = string.Empty;

    /// <summary>
    /// Prepares all host-native products and installs their exact closure after successful validation.
    /// </summary>
    /// <returns>
    /// True after deployment, or false after reporting a build failure or cancellation to MSBuild.
    /// </returns>
    public override bool Execute()
    {
        using var cancellation = new CancellationTokenSource();
        lock (m_gate)
        {
            m_cancellation = cancellation;
            if (m_canceled)
            {
                cancellation.Cancel();
            }
        }
        try
        {
            long started = Stopwatch.GetTimestamp();
            BuildCompositionContext execution = m_standardBuildEnvironment.Capture(AppContext.BaseDirectory, new BuildTargetID(TargetId));
            BuildDistribution distribution = StandardBuildDistribution.Create(execution).build;
            NativeProductContribution contribution = distribution.ResolveNativeProduct(TargetId, ProductId);
            ProductNativeBuildPlan plan = contribution.plan;
            if (NativeDependencyManifestPath.Length != 0)
            {
                using ProductNativeBuildResult imported = m_nativeDependencyManifest
                    .AcquireAsync(
                        EngineRoot,
                        NativeDependencyManifestPath,
                        TargetId,
                        Configuration.ToLowerInvariant(),
                        plan,
                        cancellation.Token
                    )
                    .GetAwaiter()
                    .GetResult();
                Deploy(imported, plan, cancellation.Token);
                Log.LogMessage(
                    MessageImportance.High,
                    $"INNO-NATIVE-CONSUME products={imported.Count} processes=0 bindingGenerations=0 elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1}"
                );
                return true;
            }
            NativeBuildContext context = new NativeBuildContext(EngineRoot, Configuration.ToLowerInvariant())
                .WithBindingGenerator(distribution.ResolveBindingGenerator(TargetId));
            NativeToolchainSelection toolchain = distribution.ResolveNativeToolchain(TargetId)
                .ResolveAsync(context, execution.host, TargetId, cancellation.Token)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            context = context.WithToolchain(toolchain);
            m_standardBuildCaches.CreateOwners(context.engineRoot, plan.steps.Select(static step => step.component).ToArray());
            IBuildEngine4 engine = BuildEngine as IBuildEngine4
                                   ?? throw new InvalidOperationException("Native preparation requires MSBuild build-lifetime ownership.");
            string scope = m_nativeBuildFingerprint.Create([context.engineRoot, context.configuration, TargetId, plan.productID], []);
            string cacheKey = "Inno.Build.NativePreparation/" + scope;
            using FileLease preparation = AcquirePreparation(
                engine,
                Path.Combine(context.engineRoot, "artifacts", "build-tools", "tasks", "native", scope + ".lock"),
                cancellation.Token
            );
            string[][][] candidates = engine.GetRegisteredTaskObject(cacheKey, RegisteredTaskObjectLifetime.Build) as string[][][] ?? [];
            ProductNativeBuildResult? prepared = null;
            string requestIdentity = string.Empty;
            foreach (string[][] candidate in candidates)
            {
                string identity = candidate[0][1];
                prepared = m_productNativePreparation.TryAcquireAsync(context, plan, candidate, identity, cancellation.Token)
                    .GetAwaiter()
                    .GetResult();
                if (prepared is null)
                {
                    continue;
                }
                requestIdentity = identity;
                break;
            }
            if (prepared is null)
            {
                requestIdentity = m_productNativePreparation.FreezeAsync(context, plan, cancellation.Token).GetAwaiter().GetResult();
            }
            bool reused = prepared is not null;
            using ProductNativeBuildResult products = prepared
                                                      ?? contribution.BuildAsync(context, cancellation.Token).GetAwaiter().GetResult();
            cancellation.Token.ThrowIfCancellationRequested();
            Deploy(products, plan, cancellation.Token);
            if (ProductId == "editor" && BindingSelectionOutputPath.Length != 0)
            {
                ProductNativeBuildStep tools = distribution.ResolveNativeProduct(TargetId, "shader-tools").plan.steps.Single();
                if (plan.steps.Any(step => step.id == tools.id && step.configuration == "release" && step.component == tools.component))
                {
                    SelectedShaderTools = products.Single(product => product.component == tools.id).directory;
                }
            }
            string[][]? completed = reused ? null : ProductNativePreparation.Capture(context, plan, products, requestIdentity);
            // Release the actual consumer before registering success; failed disposal must not cache a successful preparation.
            products.Dispose();
            cancellation.Token.ThrowIfCancellationRequested();
            if (completed is not null)
            {
                engine.UnregisterTaskObject(cacheKey, RegisteredTaskObjectLifetime.Build);
                string[][][] retained = candidates.Where(candidate => candidate[0][1] != requestIdentity).Append(completed).ToArray();
                engine.RegisterTaskObject(cacheKey, retained, RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
            }
            NativeBuildStatistics statistics = context.statistics;
            Log.LogMessage(
                MessageImportance.High,
                $"INNO-NATIVE-PREPARE request={requestIdentity} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F1} "
                + $"hashedFiles={statistics.hashedFiles} hashedBytes={statistics.hashedBytes} "
                + $"processes={statistics.nativeProcesses} products={products.Count} "
                + $"reusedPreparation={(reused ? 1 : 0)} "
                + $"bindingBatches={statistics.bindingBatches} bindingGenerations={statistics.bindingGenerations} "
                + $"outputFiles={statistics.outputFiles} outputBytes={statistics.outputBytes} "
                + $"materializedBytes={statistics.materializedBytes} managedProcesses={statistics.managedProcesses}"
            );
            foreach (NativeBuildPhaseStatistics phase in statistics.phases)
            {
                Log.LogMessage(
                    MessageImportance.High,
                    $"INNO-NATIVE-PHASE name={phase.phase} files={phase.files} bytes={phase.bytes} reusedReads={phase.reusedReads}"
                );
            }
            return true;
        }
        catch (Exception failure)
        {
            Log.LogErrorFromException(failure, showStackTrace: true);
            return false;
        }
        finally
        {
            lock (m_gate)
            {
                m_cancellation = null;
            }
        }
    }

    /// <summary>
    /// Requests process-tree retirement before or during task execution without racing token disposal.
    /// </summary>
    public void Cancel()
    {
        lock (m_gate)
        {
            m_canceled = true;
            m_cancellation?.Cancel();
        }
    }

    private void Deploy(
        ProductNativeBuildResult products,
        ProductNativeBuildPlan plan,
        CancellationToken cancellationToken
    ) {
        IReadOnlyDictionary<string, NativeBindingGenerationDescriptor> generations = products.bindingGenerations;
        Dictionary<string, NativeLibraryKind> linkage = plan.steps.Where(step => generations.ContainsKey(step.component.nativeProject))
            .GroupBy(static step => step.component.nativeProject, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => group.Select(step => step.options.libraryKind).Distinct().Single(),
                StringComparer.Ordinal
            );
        if (BindingSelectionInputPath.Length != 0)
        {
            NativeBindingGenerationDescriptor.ValidateSelection(BindingSelectionInputPath, generations, linkage);
        }
        m_productNativeDeployment.InstallAsync(products, plan, OutputDirectory, cancellationToken).GetAwaiter().GetResult();
        if (BindingSelectionOutputPath.Length != 0)
        {
            NativeBindingGenerationDescriptor.WriteSelection(BindingSelectionOutputPath, generations, linkage);
        }
    }

    private static FileLease AcquirePreparation(
        IBuildEngine4 engine,
        string path,
        CancellationToken cancellationToken
    ) {
        Task<FileLease> pending = FileLease.AcquireAsync(path, Timeout.InfiniteTimeSpan, cancellationToken).AsTask();
        if (pending.IsCompleted)
        {
            return pending.GetAwaiter().GetResult();
        }
        engine.Yield();
        try
        {
            return pending.GetAwaiter().GetResult();
        }
        finally
        {
            engine.Reacquire();
        }
    }
}
