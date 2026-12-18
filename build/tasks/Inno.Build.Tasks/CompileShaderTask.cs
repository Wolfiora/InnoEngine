using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Build.Framework;
using Inno.Build.Composition;
using Inno.Build.Distribution.Standard;
using Inno.Build.Toolchains;
using Inno.Build.Toolchains.Bgfx;
using Inno.Build.Toolchains.Bgfx.Shaders;
using Inno.Build.Toolchains.Bgfx.Tools;
using Inno.Core.IO;
using Inno.Core.Jobs;
using Inno.Rendering;

using BuildTask = Microsoft.Build.Utilities.Task;

namespace Inno.Build.Tasks;

/// <summary>
/// Connects MSBuild to the same graph compiler used by the unified build workflow.
/// </summary>
public sealed class CompileShaderTask : BuildTask, ICancelableTask
{
    private readonly JobResourceClient m_jobs = new();
    private readonly BuildArtifactManifest m_buildArtifactManifest = new();
    private readonly NativeBuildFingerprint m_nativeBuildFingerprint = new();
    private readonly NativeDependencyManifest m_nativeDependencyManifest = new();
    private readonly StandardBuildCaches m_standardBuildCaches = new();
    private readonly StandardBuildEnvironment m_standardBuildEnvironment = new();

    private readonly AtomicDirectory m_atomicDirectory = new();
    private readonly object m_gate = new();
    private CancellationTokenSource? m_cancellation;
    private bool m_canceled;

    /// <summary>
    /// Gets or sets the checkout whose native offline tools must match this build.
    /// </summary>
    [Required]
    public string EngineRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the managed and native tool configuration.
    /// </summary>
    public string Configuration { get; set; } = "Release";

    /// <summary>
    /// Gets or sets the authoring source directory.
    /// </summary>
    [Required]
    public string AssetRoot { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the source-local shader graph path.
    /// </summary>
    [Required]
    public string ShaderPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the graphics compiler target platform.
    /// </summary>
    [Required]
    public string Target { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the explicit native target of the offline compiler executed by this task.
    /// This selection is independent of the shader artifact target.
    /// </summary>
    [Required]
    public string ToolTarget { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the graphics API identifier.
    /// </summary>
    [Required]
    public string Renderer { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the compiled file inside an owned Outputs subdirectory.
    /// Its parent artifact directory is validated and atomically published with a content manifest.
    /// </summary>
    [Required]
    public string OutputFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the exact native dependency selection, disabling source production when supplied.
    /// </summary>
    public string NativeDependencyManifestPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the immutable tool directory selected by the owning product in this build.
    /// </summary>
    public string SelectedShaderTools { get; set; } = string.Empty;

    /// <summary>
    /// Compiles the requested graph artifact and reports compilation failures through MSBuild.
    /// </summary>
    /// <returns>
    /// True after writing the artifact; false when validation or compilation fails.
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
            BuildCompositionContext execution = m_standardBuildEnvironment.Capture(AppContext.BaseDirectory, new BuildTargetID(ToolTarget));
            StandardBuildDistribution distribution = StandardBuildDistribution.Create(execution);
            BgfxShaderTargetProfile platform = distribution.ResolveShaderTarget(new BuildTargetID(Target));
            if (!GraphicsApi.TryParse(Renderer, out GraphicsApi renderer))
            {
                throw new ArgumentException("The shader platform or rendering API is invalid.");
            }
            string[] tools = PrepareTools(
                execution,
                distribution.build,
                out string compilerFingerprint,
                out BuildArtifactReadLease toolLease,
                cancellation.Token
            );
            using BuildArtifactReadLease toolOwnership = toolLease;
            CompileProduct(tools, compilerFingerprint, platform, renderer, cancellation.Token);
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
    /// Cancels offline tool preparation and prevents publication of newly prepared tool products.
    /// </summary>
    public void Cancel()
    {
        lock (m_gate)
        {
            m_canceled = true;
            m_cancellation?.Cancel();
        }
    }

    private string[] PrepareTools(
        BuildCompositionContext execution,
        BuildDistribution distribution,
        out string compilerFingerprint,
        out BuildArtifactReadLease reading,
        CancellationToken cancellationToken
    ) {
        var context = new NativeBuildContext(EngineRoot, "release");
        NativeProductContribution contribution = distribution.ResolveNativeProduct(ToolTarget, "shader-tools");
        ProductNativeBuildPlan plan = contribution.plan;
        string owner = Path.Combine(context.engineRoot, "artifacts", "native");
        if (NativeDependencyManifestPath.Length == 0 && SelectedShaderTools.Length != 0)
        {
            string selected = Path.GetFullPath(SelectedShaderTools);
            string parent = Path.Combine(owner, plan.steps.Single().id, ToolTarget);
            if (Path.GetDirectoryName(selected) == parent)
            {
                compilerFingerprint = Path.GetFileName(selected);
                if (compilerFingerprint.Length != 64 || !compilerFingerprint.All(char.IsAsciiHexDigitLower))
                {
                    throw new InvalidDataException("The selected shader tool identity is invalid.");
                }
                reading = Acquire(selected, compilerFingerprint);
                try
                {
                    return Directory.GetFiles(Path.Combine(selected, "Outputs"), "*", SearchOption.AllDirectories);
                }
                catch
                {
                    reading.Dispose();
                    throw;
                }
            }
        }
        context = context.WithBindingGenerator(distribution.ResolveBindingGenerator(ToolTarget));
        string cacheKey = "Inno.Build.ShaderTools|"
                          + context.engineRoot
                          + "|"
                          + context.configuration
                          + "|"
                          + ToolTarget
                          + "|"
                          + NativeDependencyManifestPath;
        IBuildEngine4 engine = BuildEngine as IBuildEngine4
            ?? throw new InvalidOperationException("Offline tool preparation requires MSBuild's build-lifetime task ownership.");
        string leasePath = Path.Combine(
            context.engineRoot,
            "artifacts",
            "build-tools",
            "tasks",
            "native",
            ToolTarget + "-" + context.configuration + ".lock"
        );
        using FileLease lease = FileLease.AcquireAsync(leasePath, Timeout.InfiniteTimeSpan, cancellationToken)
            .GetAwaiter()
            .GetResult();
        using FileLease publicationUse = new BuildCachePublisher(
            Path.Combine(context.engineRoot, "artifacts", "native"),
            BuildCacheArtifactRole.ImmutableArtifact
        )
            .AcquireUseAsync(cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (NativeDependencyManifestPath.Length != 0)
        {
            IReadOnlyList<NativeDependencyAsset> selected = m_nativeDependencyManifest.SelectAsync(
                EngineRoot,
                NativeDependencyManifestPath,
                ToolTarget,
                context.configuration,
                plan,
                cancellationToken
            ).GetAwaiter().GetResult();
            cacheKey += "|" + string.Join("|", selected.Select(static asset => asset.sha256).Order(StringComparer.Ordinal));
        }
        // Only neutral file names cross task load contexts. MSBuild releases the record when this build ends.
        string[]? record = engine.GetRegisteredTaskObject(cacheKey, RegisteredTaskObjectLifetime.Build) as string[];
        if (record is { Length: < 3 })
        {
            throw new InvalidDataException("The build-owned offline tool product changed after preparation.");
        }
        if (record is null)
        {
            if (NativeDependencyManifestPath.Length == 0)
            {
                context = context.WithToolchain(
                    distribution.ResolveNativeToolchain(ToolTarget)
                        .ResolveAsync(context, execution.host, ToolTarget, cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult()
                );
            }
            m_standardBuildCaches.CreateOwners(context.engineRoot, plan.steps.Select(static step => step.component).ToArray());
            using ProductNativeBuildResult products = NativeDependencyManifestPath.Length == 0
                                                      ? contribution.BuildAsync(context, cancellationToken).GetAwaiter().GetResult()
                                                      : m_nativeDependencyManifest.AcquireAsync(
                                                          EngineRoot,
                                                          NativeDependencyManifestPath,
                                                          ToolTarget,
                                                          context.configuration,
                                                          plan,
                                                          cancellationToken
                                                      ).GetAwaiter().GetResult();
            NativeBuildProduct product = products.Single();
            record = [product.directory, product.fingerprint, .. product.files];
            engine.RegisterTaskObject(cacheKey, record, RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
            Log.LogMessage(
                MessageImportance.High,
                "INNO-SHADER-TOOLS prepared {0}; hashedFiles={1}; hashedBytes={2}; nativeProcesses={3}",
                product.fingerprint,
                context.statistics.hashedFiles,
                context.statistics.hashedBytes,
                context.statistics.nativeProcesses
            );
        }
        compilerFingerprint = record[1];
        reading = Acquire(record[0], compilerFingerprint);
        return record[2..];

        BuildArtifactReadLease Acquire(
            string directory,
            string fingerprint
        ) => BuildArtifactReadLease.AcquireAsync(
            directory,
            owner,
            fingerprint,
            ["Outputs", "Metadata"],
            cancellationToken: cancellationToken
        ).AsTask().GetAwaiter().GetResult();
    }

    private void CompileProduct(
        string[] tools,
        string compilerFingerprint,
        BgfxShaderTargetProfile platform,
        GraphicsApi renderer,
        CancellationToken cancellationToken
    ) {
        string output = Path.GetFullPath(OutputFile);
        string outputs = Path.GetDirectoryName(output)!;
        if (Path.GetFileName(outputs) != "Outputs")
        {
            throw new ArgumentException("A shader product must be published inside its owned Outputs directory.", nameof(OutputFile));
        }
        string directory = Path.GetDirectoryName(outputs)!;
        string runtime = Path.GetDirectoryName(typeof(CompileShaderTask).Assembly.Location)!;
        using FileLease lease = FileLease.AcquireAsync(directory + ".lock", Timeout.InfiniteTimeSpan, cancellationToken)
            .GetAwaiter()
            .GetResult();
        ShaderBuildInputs source = ShaderBuildInputs.Capture(AssetRoot, cancellationToken);
        string[] declarations =
        [
            source.fingerprint,
            compilerFingerprint,
            platform.id,
            platform.Resolve(renderer).key,
            Renderer,
            Configuration,
            ShaderPath,
            Path.GetFileName(output)
        ];
        NativeBuildInput[] inputs = Directory.EnumerateFiles(runtime)
            .Where(static path => Path.GetExtension(path) is ".dll" or ".json")
            .Order(StringComparer.Ordinal)
            .Select(path => new NativeBuildInput("compiler-runtime/" + Path.GetFileName(path), path))
            .ToArray();
        string fingerprint = m_nativeBuildFingerprint.Create(declarations, inputs, cancellationToken);
        if (BuildArtifactManifest.IsComplete(directory, fingerprint, ["Outputs", "Metadata"]))
        {
            Log.LogMessage(MessageImportance.Normal, "INNO-SHADER reused {0}: {1}", Renderer, fingerprint);
            return;
        }
        using ProcessOwnedDirectory candidateOwner = ProcessOwnedDirectory.CreateAsync(Path.GetDirectoryName(directory)!, cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        string candidate = candidateOwner.directory;
        string candidateOutputs = Path.Combine(candidate, "Outputs");
        Directory.CreateDirectory(candidateOutputs);
        try
        {
            CompileInWorker(tools, source.fingerprint, Path.Combine(candidateOutputs, Path.GetFileName(output)), cancellationToken);
            source.VerifyUnchanged(cancellationToken);
            if (m_nativeBuildFingerprint.Create(declarations, inputs, cancellationToken) != fingerprint)
            {
                throw new InvalidDataException("Shader inputs changed during compilation; the candidate was not published.");
            }
            m_buildArtifactManifest.Write(candidate, fingerprint, ["Outputs", "Metadata"]);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                m_atomicDirectory.Install(candidate, directory);
            }
            catch (DirectoryCleanupException cleanupFailure)
            {
                Log.LogWarning(cleanupFailure.Message);
            }
            Log.LogMessage(MessageImportance.Normal, "INNO-SHADER published {0}: {1}", Renderer, fingerprint);
        }
        finally
        {
            candidateOwner.Dispose();
        }
    }

    private void CompileInWorker(
        string[] tools,
        string fingerprint,
        string output,
        CancellationToken cancellationToken
    ) {
        // MSBuild loads each snapshot privately. Engine services require a process with its own default load context.
        var start = new ProcessStartInfo(StandardBuildEnvironment.ResolveManagedHost()) { UseShellExecute = false };
        start.ArgumentList.Add(typeof(ShaderWorker).Assembly.Location);
        start.ArgumentList.Add(EngineRoot);
        start.ArgumentList.Add(ToolTarget);
        start.ArgumentList.Add(Target);
        start.ArgumentList.Add(Renderer);
        start.ArgumentList.Add(AssetRoot);
        start.ArgumentList.Add(fingerprint);
        start.ArgumentList.Add(ShaderPath);
        start.ArgumentList.Add(output);
        foreach (string path in tools)
        {
            start.ArgumentList.Add(path);
        }
        ProcessOutput result = m_jobs.RunProcessAsync(start, cancellationToken: cancellationToken)
            .GetAwaiter()
            .GetResult();
        Log.LogMessage(MessageImportance.Normal, "{0}", result.output);
        if (result.exitCode != 0)
        {
            throw new InvalidDataException($"Shader compilation exited with code {result.exitCode}. {result.error}");
        }
        if (result.error.Length > 0)
        {
            Log.LogMessage(MessageImportance.High, "{0}", result.error);
        }
    }
}
