using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Plugins.Authoring;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Produces deterministic runtime and editor script artifacts from one authoring snapshot.
/// </summary>
public sealed class ScriptCompiler : IDisposable
{
    private readonly ScriptSourceDiscovery m_sourceDiscovery = new();
    private readonly ScriptCompilerSession? m_session;
    private readonly ScriptApiCatalog m_api = new();
    private readonly AssetPipeline m_assets;
    private readonly ScriptArtifactCache m_artifacts;
    private readonly ScriptCompilerEngine m_engine = new();
    private readonly ScriptProjectGenerator m_projects = new();
    private readonly ScriptCompilerOptions m_options;
    private readonly PluginEnvironment m_plugins;
    private readonly FrameworkReferenceResolver m_framework = new();

    /// <summary>
    /// Creates a compiler over explicit authoring services owned by one host.
    /// </summary>
    /// <param name="options">
    /// The project and derived-cache locations used by compilation.
    /// </param>
    /// <param name="assets">
    /// The authoring asset pipeline supplying committed source artifacts.
    /// </param>
    /// <param name="plugins">
    /// The Plugin environment supplying the candidate Plugin source generation.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when an owner argument is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the project root is empty.
    /// </exception>
    public ScriptCompiler(
        ScriptCompilerOptions options,
        AssetPipeline assets,
        PluginEnvironment plugins
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(options.compilationEnvironment);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.projectRootDirectory);
        m_options = new ScriptCompilerOptions
        {
            projectRootDirectory = Path.GetFullPath(options.projectRootDirectory),
            compilationEnvironment = options.compilationEnvironment,
            workerHost = options.workerHost,
            workerEntryAssembly = options.workerEntryAssembly,
            retainWorkersForSdkAdmission = options.retainWorkersForSdkAdmission,
            presentationCompiler = options.presentationCompiler
        };
        if (m_options.workerHost is not null)
        {
            m_session = new ScriptCompilerSession(m_options);
        }
        m_assets = assets;
        m_plugins = plugins;
        m_artifacts = new ScriptArtifactCache(m_options.outputDirectory);
    }

    /// <summary>
    /// Gets the canonical project directory used for private worker authentication.
    /// </summary>
    public string projectDirectory => m_options.projectRootDirectory;

    /// <summary>
    /// Gets the current resident compiler process identifier while connected.
    /// </summary>
    public int? processID => m_session?.processID;

    /// <summary>
    /// Declares that tool admission must not depend on the exit of this project's live script workers.
    /// </summary>
    /// <returns>
    /// A scope to dispose when the operation completes.
    /// </returns>
    public IDisposable? RetainWorkersForProcessAdmission()
    {
        IDisposable? workers = m_options.retainWorkersForSdkAdmission?.Invoke();
        IDisposable? compiler = m_session?.RetainForSdkAdmission();
        return workers is null ? compiler : compiler is null ? workers : new WorkerRetention(compiler, workers);
    }

    /// <summary>
    /// Gets the additional source extensions supplied by the selected Editor presentation compiler.
    /// </summary>
    public IReadOnlyList<string> presentationSourceExtensions => m_options.presentationCompiler?.sourceExtensions ?? [];

    /// <summary>
    /// Regenerates IDE project files from a completed authoring compilation or the current source graph.
    /// </summary>
    /// <param name="compilation">
    /// The successful authoring compilation to project. Null captures project inputs for a standalone projection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels waiting for the IDE publication lease. Once admitted, the writer completes publication.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// The caller canceled before acquiring the projection lease.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The supplied result does not contain a successful authoring compilation.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the authoring asset pipeline is not initialized.
    /// </exception>
    public void GenerateProjectFiles(
        ScriptCompilationResult? compilation = null,
        CancellationToken cancellationToken = default
    ) => GenerateProjectFilesAsync(compilation, cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Publishes IDE project files while yielding to asynchronous Compiler admission and protocol waits.
    /// </summary>
    /// <param name="compilation">
    /// A successful authoring result from this compiler, or null to capture inputs on the calling thread.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels capture, admission or the active Compiler exchange.
    /// </param>
    /// <returns>
    /// Completion after publication or the observed compilation failure.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The result belongs to another project or lacks a successful authoring generation.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The authoring pipeline is unavailable or the worker cannot admit this operation.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The caller canceled publication or the Compiler exchange timed out.
    /// </exception>
    public async Task GenerateProjectFilesAsync(
        ScriptCompilationResult? compilation = null,
        CancellationToken cancellationToken = default
    ) {
        if (compilation is not null && m_session is null)
        {
            if (!compilation.success || compilation.projectInputs is not { } inputs || !ReferenceEquals(inputs.owner, m_options))
            {
                throw new ArgumentException("Expected an authoring generation from this project.", nameof(compilation));
            }
            m_projects.Publish(inputs, cancellationToken);
            return;
        }

        ScriptCompilationManifest manifest;
        if (compilation is null)
        {
            using IDisposable? workers = m_options.retainWorkersForSdkAdmission?.Invoke();
            using IDisposable? retention = m_session?.RetainForSdkAdmission();
            ScriptSourceSet sources = m_sourceDiscovery.Discover(
                m_assets,
                m_plugins,
                includeEditor: true,
                presentationCompiler: m_options.presentationCompiler
            );
            manifest = await new ScriptManifestCapture(m_options)
                .CaptureAsync(sources, null, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (compilation.success && ReferenceEquals(compilation.owner, m_options)
                 && compilation.manifest is { sources.includesEditor: true } captured
        ) {
            manifest = captured;
        }
        else
        {
            throw new ArgumentException("Expected an authoring generation from this project.", nameof(compilation));
        }

        if (m_session is not null)
        {
            await m_session.ProjectAsync(manifest, cancellationToken).ConfigureAwait(false);
            return;
        }
        var projection = new ScriptProjectInputs(m_options, manifest, m_framework, m_api, cancellationToken);
        m_projects.Publish(projection, cancellationToken);
    }

    /// <summary>
    /// Compiles a complete runtime and editor candidate generation without activating it.
    /// </summary>
    /// <param name="progress">
    /// Optional observer for monotonic compiler progress.
    /// </param>
    /// <param name="sourceSnapshot">
    /// Optional isolated authoring sources. Capture on its owner thread and keep its transaction
    /// alive until compilation drains; null selects the current Plugin candidate or active sources.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels compilation before an artifact generation is committed.
    /// </param>
    /// <returns>
    /// The immutable diagnostics and artifacts produced by the compilation attempt.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="cancellationToken"/> is canceled.
    /// </exception>
    /// <exception cref="IOException">
    /// Artifact publication fails, or cleanup fails after a complete cache tree commits.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The filesystem continues denying artifact access after the bounded Core IO wait.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Cache replacement and restoration both fail; the exception identifies the preserved previous tree.
    /// </exception>
    /// <remarks>
    /// Source discovery captures live inputs on the owner thread. Reference generation, Roslyn and
    /// artifact writes run in the background; progress observers must accept callbacks from either thread.
    /// Retain the source generation until the returned operation drains, including after cancellation.
    /// Complete cache trees use Core IO atomic publication and replacement. A committed cache remains
    /// valid if cleanup of its previous tree fails; compilation does not activate either generation.
    /// </remarks>
    public ValueTask<ScriptCompilationResult> CompileAuthoringGenerationAsync(
        IProgress<ScriptCompilationProgress>? progress = null,
        IAssetSourceSnapshot? sourceSnapshot = null,
        CancellationToken cancellationToken = default
    ) => m_engine.CompileAsync(
        m_options,
        m_assets,
        m_plugins,
        m_framework,
        m_api,
        includeEditor: true,
        deploymentInputs: null,
        progress is null
        ? null
        : (
            fraction,
            stage
        ) => progress.Report(new ScriptCompilationProgress(fraction, stage)),
        m_session,
        sourceSnapshot,
        cancellationToken
    );

    /// <summary>
    /// Compiles only the runtime assembly closure required by a deployed Player and binds it to that Player runtime.
    /// </summary>
    /// <param name="deploymentInputs">
    /// The verified Player Support Pack references and generators whose contracts will execute the emitted scripts.
    /// </param>
    /// <param name="progress">
    /// Optional observer for monotonic compiler progress.
    /// </param>
    /// <param name="cancellationToken">
    /// The token that cancels compilation before an artifact generation is committed.
    /// </param>
    /// <returns>
    /// The immutable diagnostics and runtime-only artifacts produced by the compilation attempt.
    /// Missing or mismatched selected Player inputs return failure before project source compilation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when <paramref name="cancellationToken"/> is canceled.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="deploymentInputs"/> is null.
    /// </exception>
    /// <exception cref="IOException">
    /// Artifact publication fails, or cleanup fails after a complete cache tree commits.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The filesystem continues denying artifact access after the bounded Core IO wait.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Cache replacement and restoration both fail; the exception identifies the preserved previous tree.
    /// </exception>
    /// <remarks>
    /// Complete cache trees use Core IO atomic publication and replacement. Cancellation before commit
    /// preserves the previous tree; cancellation does not undo a committed cache. Cleanup failure after
    /// commit preserves the installed tree and remaining backup without activating a generation.
    /// </remarks>
    public ValueTask<ScriptCompilationResult> CompileRuntimeDeploymentAsync(
        ScriptRuntimeDeploymentInputs deploymentInputs,
        IProgress<ScriptCompilationProgress>? progress = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(deploymentInputs);
        return m_engine.CompileAsync(
            m_options,
            m_assets,
            m_plugins,
            m_framework,
            m_api,
            includeEditor: false,
            deploymentInputs: deploymentInputs,
            progress is null
            ? null
            : (
                fraction,
                stage
            ) => progress.Report(new ScriptCompilationProgress(fraction, stage)),
            session: m_session,
            cancellationToken: cancellationToken
        );
    }

    /// <summary>
    /// Removes unreferenced compiler generations while retaining the supplied active directories.
    /// </summary>
    /// <param name="retainedDirectories">
    /// The generation directories that remain reachable from active runtime sessions.
    /// </param>
    /// <returns>
    /// The number of obsolete generation directories removed from the compiler cache.
    /// </returns>
    public int CollectArtifacts(IEnumerable<string?> retainedDirectories)
    {
        ArgumentNullException.ThrowIfNull(retainedDirectories);
        return m_artifacts.Collect(retainedDirectories);
    }

    /// <summary>
    /// Starts preparing SDK metadata and API profiles for the open project.
    /// </summary>
    public void Prewarm() => m_session?.Prewarm();

    /// <summary>
    /// Retires this project's resident compiler and cancels startup work.
    /// </summary>
    public void Dispose() => m_session?.Dispose();

    private sealed class WorkerRetention(
        IDisposable compiler,
        IDisposable workers
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            compiler.Dispose();
            workers.Dispose();
        }
    }
}
