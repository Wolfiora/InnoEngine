using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Settings;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.Plugins.Authoring;
using Inno.Scripting.Compiler;

namespace Inno.Scripting.Reload;

/// <summary>
/// Watches, compiles, and atomically activates one project's C# script assemblies.
/// </summary>
public sealed class ScriptReloadHost : IDisposable
{
    private const float COMPILATION_PROGRESS_SHARE = 0.8f;
    private const float STAGING_PROGRESS = 0.86f;
    private const float MIGRATION_PROGRESS = 0.94f;
    private const float UNLOAD_VERIFICATION_PROGRESS = 0.97f;

    private readonly object m_sync = new();
    private readonly AssetPipeline m_assets;
    private readonly ScriptCompiler m_compiler;
    private readonly ModuleHost m_modules;
    private readonly DiagnosticHub m_diagnostics;
    private readonly DiagnosticSource m_activationSource;
    private readonly DiagnosticReporter m_activationDiagnostics;
    private readonly ScriptReloadOptions m_options;
    private readonly PluginEnvironment m_plugins;
    private readonly ProjectSettingsStore m_settings;
    private readonly IScriptReloadCoordinator m_reloads;
    private readonly Func<ScriptModuleDeployment, IModuleSource> m_moduleSourceFactory;
    private readonly SemaphoreSlim m_compileGate = new(1, 1);
    private readonly CancellationTokenSource m_lifetimeCancellation = new();

    private readonly TaskCompletionSource<Exception?> m_disposalCompleted = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    private readonly CancellationToken m_lifetimeToken;
    private readonly Dictionary<string, AssemblyModuleHandle> m_pluginModules = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> m_activeModuleFingerprints = new(StringComparer.Ordinal);
    private CancellationTokenSource? m_activeCompilationCancellation;
    private ScriptCompilationResult? m_activeCompilation;
    private PendingReload? m_pendingCompilation;
    private ScriptCompilationResult? m_lastCompilation;
    private AssemblyModuleHandle? m_runtimeScriptModule;
    private AssemblyModuleHandle? m_editorScriptModule;
    private ScriptReloadProgress m_progress = new(0, 0f, "Waiting for script changes.", false);
    private long m_progressOperation;
    private long m_activeProgressOperation;
    private long m_retiringProgressOperation;
    private bool m_acceptCompilerProgress;
    private long m_lastCompileRequestTimestamp;
    private long m_compilationStartedTimestamp;
    private TimeSpan m_lastCompilationElapsed;
    private ScriptReloadRequest m_requestedReload;
    private Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)> m_inputs = [];
    private bool m_compileWithoutDebounce;
    private bool m_publishingGeneration;
    private int m_disposeStarted;
    private int m_isCompiling;
    private volatile bool m_disposed;

    /// <summary>
    /// Creates a reload host for one compiler and runtime module owner.
    /// </summary>
    /// <param name="options">
    /// The automatic compilation, debounce, and long-running warning policy.
    /// </param>
    /// <param name="compiler">
    /// The compiler that produces immutable candidate script generations.
    /// </param>
    /// <param name="assets">
    /// The authoring asset pipeline that supplies committed source artifacts.
    /// </param>
    /// <param name="plugins">
    /// The Plugin environment that owns active and candidate source generations.
    /// </param>
    /// <param name="modules">
    /// The module host that atomically activates compiled assemblies.
    /// </param>
    /// <param name="settings">
    /// The project settings store rebuilt with each committed Plugin generation.
    /// </param>
    /// <param name="reloads">
    /// The host-owned coordinator that commits dependent state together with script generations.
    /// </param>
    /// <param name="diagnostics">
    /// The host-owned diagnostic hub. This reload host owns and retires its activation reporter.
    /// </param>
    /// <param name="moduleSourceFactory">
    /// The composition-owned factory that chooses the loading policy for each immutable script module.
    /// It must return a fresh source without activating or publishing the module.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when any required dependency is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the configured debounce duration is negative.
    /// </exception>
    public ScriptReloadHost(
        ScriptReloadOptions options,
        ScriptCompiler compiler,
        AssetPipeline assets,
        PluginEnvironment plugins,
        ModuleHost modules,
        ProjectSettingsStore settings,
        IScriptReloadCoordinator reloads,
        DiagnosticHub diagnostics,
        Func<ScriptModuleDeployment, IModuleSource> moduleSourceFactory
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(reloads);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(moduleSourceFactory);
        if (options.debounceMilliseconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Debounce duration cannot be negative.");
        }
        if (options.compilationWarningTimeout <= TimeSpan.Zero
            && options.compilationWarningTimeout != Timeout.InfiniteTimeSpan
        ) {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Compilation warning timeout must be positive or infinite."
            );
        }
        if (options.unloadCollectionInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Unload collection interval cannot be negative.");
        }
        if (options.unloadRetentionTimeout <= TimeSpan.Zero
            && options.unloadRetentionTimeout != Timeout.InfiniteTimeSpan
        ) {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Unload retention timeout must be positive or infinite."
            );
        }
        m_assets = assets;
        m_compiler = compiler;
        m_plugins = plugins;
        m_modules = modules;
        m_settings = settings;
        m_reloads = reloads;
        m_moduleSourceFactory = moduleSourceFactory;
        m_options = new ScriptReloadOptions
        {
            autoCompile = options.autoCompile,
            debounceMilliseconds = options.debounceMilliseconds,
            compilationWarningTimeout = options.compilationWarningTimeout,
            unloadCollectionInterval = options.unloadCollectionInterval,
            unloadRetentionTimeout = options.unloadRetentionTimeout
        };
        m_modules.generations.Configure(new AssemblyUnloadBarrierOptions
        {
            collectionInterval = options.unloadCollectionInterval,
            retentionTimeout = options.unloadRetentionTimeout
        });
        m_lifetimeToken = m_lifetimeCancellation.Token;
        m_diagnostics = diagnostics;
        m_activationSource = new DiagnosticSource($"inno.scripting.activation/{Guid.NewGuid():N}", "Script extension activation");
        m_activationDiagnostics = diagnostics.CreateReporter(m_activationSource);
    }

    /// <summary>
    /// Gets whether a compilation currently owns the compiler gate.
    /// </summary>
    public bool isCompiling => Volatile.Read(ref m_isCompiling) != 0;

    /// <summary>
    /// Gets whether source or plugin changes are waiting to be compiled.
    /// </summary>
    public bool isCompilationPending
    {
        get
        {
            lock (m_sync)
            {
                return m_requestedReload != ScriptReloadRequest.None;
            }
        }
    }

    /// <summary>
    /// Gets one atomically published operation, fraction, stage and cancellation snapshot.
    /// </summary>
    public ScriptReloadProgress progress => Volatile.Read(ref m_progress);

    /// <summary>
    /// Gets the elapsed duration of the active or most recently completed compilation.
    /// </summary>
    public TimeSpan compilationElapsed
    {
        get
        {
            long started = Volatile.Read(ref m_compilationStartedTimestamp);
            return isCompiling && started != 0
                   ? TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - started))
                   : m_lastCompilationElapsed;
        }
    }

    /// <summary>
    /// Gets whether the active compilation exceeded the configured warning duration.
    /// </summary>
    public bool isCompilationTakingLong
        => isCompiling
           && m_options.compilationWarningTimeout != Timeout.InfiniteTimeSpan
           && compilationElapsed >= m_options.compilationWarningTimeout;

    /// <summary>
    /// Gets the most recently completed compilation.
    /// </summary>
    public ScriptCompilationResult? lastCompilation
    {
        get
        {
            lock (m_sync)
            {
                return m_lastCompilation;
            }
        }
    }

    /// <summary>
    /// Gets the compilation whose modules are authoritative for authoring. A rejected candidate leaves it intact.
    /// </summary>
    public ScriptCompilationResult? activeCompilation
    {
        get
        {
            lock (m_sync)
            {
                return m_activeCompilation;
            }
        }
    }

    /// <summary>
    /// Gets whether retired collectible assembly generations are still being verified for unload.
    /// </summary>
    public bool isUnloadVerificationPending
    {
        get
        {
            lock (m_sync)
            {
                return m_modules.generations.state == GenerationState.AwaitingCollection;
            }
        }
    }

    /// <summary>
    /// Gets whether a retired generation exceeded the retention threshold and permanently stopped this host.
    /// </summary>
    public bool isFaulted
    {
        get
        {
            lock (m_sync)
            {
                return m_modules.generations.state == GenerationState.Faulted;
            }
        }
    }

    /// <summary>
    /// Subscribes to committed asset changes and queues a cache-aware initial compilation request.
    /// </summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_assets.isInitialized)
        {
            throw new InvalidOperationException("ScriptReloadHost requires AssetPipeline to be initialized first.");
        }
        m_assets.Update();
        m_inputs = CaptureInputs();
        m_assets.changed -= OnAssetDatabaseChanged;
        m_assets.changed += OnAssetDatabaseChanged;
        m_assets.sourceMountsChanged -= OnSourceMountsChanged;
        m_assets.sourceMountsChanged += OnSourceMountsChanged;
        m_plugins.activationCandidateChanged -= OnPluginActivationCandidateChanged;
        m_plugins.activationCandidateChanged += OnPluginActivationCandidateChanged;
        if (m_options.autoCompile)
        {
            lock (m_sync)
            {
                bool hasActiveScripting = m_modules.isInitialized
                                          && m_modules.modules.Any(static module => module.domain == AssemblyDomain.InnoScripting);
                m_requestedReload = m_plugins.hasPendingActivation
                                    ? ScriptReloadRequest.ReloadPlugins
                                    : hasActiveScripting
                                      ? ScriptReloadRequest.Recompile
                                      : ScriptReloadRequest.ReloadScripting;
                m_compileWithoutDebounce = true;
                m_lastCompileRequestTimestamp = Environment.TickCount64;
                Volatile.Write(
                    ref m_progress,
                    new ScriptReloadProgress(++m_progressOperation, 0f, "Initial scripting cache probe queued.", false)
                );
            }
        }
    }

    /// <summary>
    /// Requests cancellation of the active compilation without changing the active script generation.
    /// </summary>
    /// <param name="operationID">
    /// The observed request; a stale cancellation is rejected.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when an active compilation received the request.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public bool CancelCompilation(long operationID)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        CancellationTokenSource? cancellation;
        lock (m_sync)
        {
            if (operationID != m_progress.operationID || operationID != m_activeProgressOperation)
            {
                return false;
            }
            cancellation = m_activeCompilationCancellation;
            if (cancellation is not null)
            {
                SetCompilationProgress(m_progress.fraction, "Canceling script compilation...", operationID, cancellationRequested: true);
            }
        }
        if (cancellation is null)
        {
            return false;
        }
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        return true;
    }

    /// <summary>
    /// Queues an explicit incremental recompilation of changed script assemblies for the next eligible frame.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void RecompileScripting() => QueueReload(ScriptReloadRequest.Recompile, skipDebounce: true);

    /// <summary>
    /// Drains committed source changes on the asset owner thread even when admission is deferred.
    /// </summary>
    public void ReconcileInputs()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_assets.isInitialized && m_options.autoCompile)
        {
            m_assets.Update();
        }
    }

    /// <summary>
    /// Queues a complete rebuild of both scripting load contexts while retaining the plugin generation.
    /// Valid cached artifacts are reused.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void ReloadScripting() => QueueReload(ScriptReloadRequest.ReloadScripting);

    /// <summary>
    /// Queues replacement of the unified plugin generation and both dependent scripting generations.
    /// Valid script artifacts are reused when plugin reference fingerprints are unchanged.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void ReloadPlugins() => QueueReload(ScriptReloadRequest.ReloadPlugins);

    /// <summary>
    /// Starts a pending compilation after the configured quiet period has elapsed.
    /// </summary>
    /// <param name="compilation">
    /// The started compilation task, or <see langword="null"/> when none was ready.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a pending compilation was started.
    /// </returns>
    /// <remarks>
    /// Initial startup and explicit incremental recompilation do not observe the file-change debounce.
    /// </remarks>
    public bool TryCompilePending(out Task<ScriptCompilationResult>? compilation)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!m_modules.generations.TryAcquireChange("start pending script compilation", out IDisposable? admission))
        {
            compilation = null;
            return false;
        }
        admission!.Dispose();
        ScriptReloadRequest request;
        long operation;
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (!CanStartCompilationLocked())
            {
                compilation = null;
                return false;
            }
        }
        if (m_assets.isInitialized)
        {
            // Fold asset notifications into the request that will capture their inputs.
            m_assets.Update();
            m_inputs = CaptureInputs();
        }
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (!CanStartCompilationLocked())
            {
                compilation = null;
                return false;
            }
            request = m_requestedReload;
            operation = m_progress.operationID;
            m_requestedReload = ScriptReloadRequest.None;
            m_compileWithoutDebounce = false;
            Volatile.Write(ref m_isCompiling, 1);
        }
        try
        {
            PluginUnavailabilityPlan? unavailability = request == ScriptReloadRequest.ReloadPlugins
                                                       ? CapturePluginUnavailabilityPlan()
                                                       : null;
            compilation = CompileAsync(request, unavailability, operation).AsTask();
            return true;
        }
        catch
        {
            Volatile.Write(ref m_isCompiling, 0);
            throw;
        }
    }

    /// <summary>
    /// Applies the latest compiled generation at a main-thread safe point. When compilation fails, removal
    /// retires the unavailable modules and their dependents. A failed update to an installed module retains its active code.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when modules were replaced or retired; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public bool ApplyPendingReload()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        PendingReload? pending;
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (m_modules.generations.state == GenerationState.AwaitingCollection)
            {
                throw new InvalidOperationException(
                    "A new script generation cannot activate before the previous unload barrier completes."
                );
            }
            pending = m_pendingCompilation;
            if (pending is not null && m_requestedReload != ScriptReloadRequest.None)
            {
                if (pending.request > m_requestedReload)
                {
                    m_requestedReload = pending.request;
                }
                m_pendingCompilation = null;
                pending = null;
            }
        }
        if (pending is null)
        {
            return false;
        }

        try
        {
            ReloadPlan plan = SelectReloadPlan(pending);
            if (plan.requests.Count == 0 && plan.removedModuleNames.Count == 0)
            {
                m_plugins.ApplyPendingChange();
                ResolveActivationFailures(plan);
                CompletePendingReload(pending);
                m_reloads.RefreshDiagnostics();
                SetCompilationProgress(1f, "No scripting changes detected.", pending.operationID);
                return false;
            }

            SetCompilationProgress(STAGING_PROGRESS, "Staging script reload candidates...", pending.operationID);
            using AssemblyReloadSession reload = m_modules.BeginReload(
                plan.requests.Select(m_moduleSourceFactory).ToArray(),
                plan.removedModuleNames
            );
            SetCompilationProgress(MIGRATION_PROGRESS, "Restoring active editor state...", pending.operationID);
            IAssemblyUnloadProbe unload = PublishGeneration(reload);
            m_modules.generations.TrackRetirement(unload);
            m_retiringProgressOperation = pending.operationID;
            RefreshModuleHandles();
            UpdateActiveFingerprints(plan);
            string completedStatus = pending.unavailability is null
                                     ? "Script reload completed."
                                     : "Plugin availability change committed. Unavailable scene types are preserved as Missing until their "
                                       + "Stable IDs return.";
            SetCompilationProgress(
                !isUnloadVerificationPending ? 1f : UNLOAD_VERIFICATION_PROGRESS,
                !isUnloadVerificationPending
                ? completedStatus
                : completedStatus + " Verifying retired assembly unload...",
                pending.operationID
            );
            m_reloads.RefreshDiagnostics();
            ResolveActivationFailures(plan);
            CompletePendingReload(pending);
            return true;
        }
        catch (Exception exception)
        {
            PublishActivationFailures(exception);
            throw;
        }
    }

    /// <summary>
    /// Generates standard SDK-style game/editor projects and a solution for IDE tooling.
    /// </summary>
    /// <param name="compilation">
    /// The successful compilation to project, or null for a standalone refresh of the current graph.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The supplied result does not contain this host's authoring compilation inputs.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void GenerateProjectFiles(ScriptCompilationResult? compilation = null)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (compilation is null && m_assets.isInitialized)
        {
            m_assets.Update();
            m_assets.Rescan();
        }
        m_compiler.GenerateProjectFiles(compilation);
    }

    /// <summary>
    /// Cancels and waits for active compilation work, stops Asset Database observation, and unloads
    /// the active script module.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref m_disposeStarted, 1) != 0)
        {
            Exception? previousFailure = m_disposalCompleted.Task.GetAwaiter().GetResult();
            if (previousFailure is not null)
            {
                ExceptionDispatchInfo.Capture(previousFailure).Throw();
            }
            return;
        }
        Exception? disposalFailure = null;
        try
        {
            m_disposed = true;
            m_lifetimeCancellation.Cancel();
            m_compileGate.Wait();
            try
            {
                if (m_assets.isInitialized)
                {
                    m_assets.changed -= OnAssetDatabaseChanged;
                    m_assets.sourceMountsChanged -= OnSourceMountsChanged;
                }
                m_plugins.activationCandidateChanged -= OnPluginActivationCandidateChanged;
                lock (m_sync)
                {
                    m_requestedReload = ScriptReloadRequest.None;
                    m_compileWithoutDebounce = false;
                    m_pendingCompilation = null;
                }
                if (m_modules.isInitialized)
                {
                    // Shutdown is a new module publication and must not overlap a previous GC barrier.
                    m_modules.generations.Wait();
                    AssemblyModuleHandle[] modules =
                    [
                        .. new[] { m_editorScriptModule, m_runtimeScriptModule }
                            .OfType<AssemblyModuleHandle>(),
                        .. m_pluginModules.Values
                    ];
                    if (modules.Length > 0)
                    {
                        _ = m_modules.Unload(modules);
                    }
                    m_pluginModules.Clear();
                    m_runtimeScriptModule = null;
                    m_editorScriptModule = null;
                    if (modules.Length > 0 && m_assets.isInitialized)
                    {
                        m_assets.Rescan();
                    }
                }
                m_activeCompilation = null;
            }
            finally
            {
                m_compileGate.Release();
                m_lifetimeCancellation.Dispose();
            }
            GC.SuppressFinalize(this);
        }
        catch (Exception exception)
        {
            disposalFailure = exception;
            throw;
        }
        finally
        {
            m_activationDiagnostics.Dispose();
            m_disposalCompleted.TrySetResult(disposalFailure);
        }
    }

    /// <summary>
    /// Advances cooperative unload verification for retired script generations.
    /// </summary>
    /// <param name="failure">
    /// Receives the retention failure after all verification attempts, otherwise <see langword="null"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when no additional verification frame is required.
    /// </returns>
    public bool AdvanceUnloadVerification(out Exception? failure)
    {
        failure = m_modules.generations.failure;
        if (failure is not null)
        {
            SetCompilationProgress(
                progress.fraction,
                "Generation retirement failed. Restart the host before Play, Build, Export or reload."
            );
            return true;
        }
        try
        {
            if (!m_modules.generations.Advance())
            {
                SetCompilationProgress(
                    UNLOAD_VERIFICATION_PROGRESS,
                    "Verifying retired generation unload...",
                    m_retiringProgressOperation
                );
                return false;
            }
            SetCompilationProgress(1f, "Generation publication and retired assembly unload completed.", m_retiringProgressOperation);
            return true;
        }
        catch (Exception exception)
        {
            failure = exception;
            SetCompilationProgress(
                progress.fraction,
                "Generation retirement failed. Restart the host before Play, Build, Export or reload."
            );
            return true;
        }
    }

    private void ResolveActivationFailures(ReloadPlan plan)
    {
        HashSet<string> resolved = plan.requests.Select(static request => request.moduleName)
            .Concat(plan.removedModuleNames)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> installed = m_plugins.discovery.candidates
            .Select(static candidate => candidate.manifest.pluginId)
            .ToHashSet(StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in m_diagnostics.Capture()
            .Where(report => report.source == m_activationSource)
            .SelectMany(static report => report.diagnostics)
        ) {
            if (diagnostic.semanticID is { } owner && resolved.Contains(owner)
                || diagnostic.origin?.providerID is { } provider && !installed.Contains(provider)
            ) {
                m_activationDiagnostics.Resolve(diagnostic.code, diagnostic.semanticID, diagnostic.objectID);
            }
        }
    }

    private void PublishActivationFailures(Exception exception)
    {
        if (exception is TypeActivationException activation)
        {
            TypeActivationFailure failure = activation.failure;
            PluginCandidate? plugin = m_plugins.compilationPlugins.SingleOrDefault(
                candidate => "Plugin." + candidate.manifest.pluginId == failure.moduleName
            );
            string ownerID = failure.moduleName ?? failure.assemblyName;
            m_activationDiagnostics.Publish(new Diagnostic(
                "INNO-EXT-ACTIVATION",
                activation.ToString(),
                DiagnosticSeverity.Error,
                semanticID: ownerID,
                location: plugin is null ? null : new DiagnosticLocation(plugin.sourcePath)
            )
            {
                origin = new DiagnosticOrigin(
                    ownerID,
                    failure.moduleGeneration == 0 ? failure.catalogVersion : failure.moduleGeneration,
                    failure.typeID,
                    failure.affectedTypes,
                    plugin?.manifest.pluginId,
                    plugin?.contentHash
                )
            });
            return;
        }
        if (exception is AggregateException aggregate)
        {
            foreach (Exception inner in aggregate.InnerExceptions)
            {
                PublishActivationFailures(inner);
            }
        }
        else if (exception.InnerException is { } inner)
        {
            PublishActivationFailures(inner);
        }
    }

    private async ValueTask<ScriptCompilationResult> CompileAsync(
        ScriptReloadRequest request,
        PluginUnavailabilityPlan? unavailability,
        long operation,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        using CancellationTokenSource linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            m_lifetimeToken
        );
        CancellationToken effectiveCancellation = linkedCancellation.Token;
        await m_compileGate.WaitAsync(effectiveCancellation).ConfigureAwait(false);
        try
        {
            effectiveCancellation.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(m_disposed, this);
            Volatile.Write(ref m_compilationStartedTimestamp, Environment.TickCount64);
            lock (m_sync)
            {
                m_activeCompilationCancellation = linkedCancellation;
                m_activeProgressOperation = operation;
                m_acceptCompilerProgress = true;
            }
            SetCompilationProgress(0f, "Preparing script compilation...", operation, canCancel: true);
            ScriptCompilationResult result;
            try
            {
                result = await m_compiler
                    .CompileAuthoringGenerationAsync(
                        new ScriptProgressObserver((
                            progress,
                            status
                        ) => SetCompilationProgress(
                            progress * COMPILATION_PROGRESS_SHARE,
                            progress >= 1f ? "Compilation finished; waiting for generation activation and state recovery." : status,
                            operation,
                            isCompilerUpdate: true
                        )),
                        cancellationToken: effectiveCancellation
                    )
                    .ConfigureAwait(false);
                // Worker publication bypasses authoring activation. Collect while the compile
                // gate still protects this request, including partial builds and supersession.
                if (!result.success || result.outputDirectory != m_lastCompilation?.outputDirectory)
                {
                    string? previous = m_lastCompilation?.outputDirectory;
                    _ = m_compiler.CollectArtifacts([activeCompilation?.outputDirectory, previous, result.outputDirectory]);
                }
            }
            catch (OperationCanceledException) when (effectiveCancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                result = ScriptCompilationResult.Failure(
                    new ScriptDiagnostic(
                        "INNO0001",
                        DiagnosticSeverity.Error,
                        exception.ToString(),
                        filePath: null,
                        line: 0,
                        column: 0
                    )
                );
            }
            lock (m_sync)
            {
                if (!m_disposed)
                {
                    m_acceptCompilerProgress = false;
                    if (m_requestedReload != ScriptReloadRequest.None || operation != m_progress.operationID)
                    {
                        if (request > m_requestedReload)
                        {
                            m_requestedReload = request;
                        }
                        m_pendingCompilation = null;
                    }
                    else if (result.success || unavailability is not null)
                    {
                        m_lastCompilation = result;
                        m_pendingCompilation = new PendingReload(
                            result,
                            request,
                            operation,
                            result.success ? null : unavailability
                        );
                    }
                    else
                    {
                        m_lastCompilation = result;
                        m_pendingCompilation = null;
                    }
                    SetCompilationProgress(
                        result.success || unavailability is not null ? COMPILATION_PROGRESS_SHARE : progress.fraction,
                        m_requestedReload != ScriptReloadRequest.None
                        ? "Compilation superseded by a queued reload request."
                        : result.success
                          ? "Script compilation completed; waiting for generation activation and state recovery."
                          : unavailability is not null
                            ? "Compilation failed after a Plugin availability change; the unavailable "
                              + "generation is ready to activate."
                            : "Script compilation failed.",
                        operation
                    );
                }
            }
            return result;
        }
        finally
        {
            long started = Interlocked.Exchange(ref m_compilationStartedTimestamp, 0);
            if (started != 0)
            {
                m_lastCompilationElapsed = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - started));
            }
            lock (m_sync)
            {
                if (ReferenceEquals(m_activeCompilationCancellation, linkedCancellation))
                {
                    m_activeCompilationCancellation = null;
                    m_acceptCompilerProgress = false;
                }
            }
            Volatile.Write(ref m_isCompiling, 0);
            m_compileGate.Release();
        }
    }

    private bool CanStartCompilationLocked()
        => m_modules.generations.state != GenerationState.AwaitingCollection
           && m_requestedReload != ScriptReloadRequest.None
           && !isCompiling
           && (m_compileWithoutDebounce || Environment.TickCount64 - m_lastCompileRequestTimestamp >= m_options.debounceMilliseconds);

    private void OnAssetDatabaseChanged(AssetChangeSet changeSet)
    {
        if (m_disposed || !m_options.autoCompile)
        {
            return;
        }
        if (!changeSet.changes.Any(change => (
            !change.assetPath.isValid
            || string.IsNullOrEmpty(change.assetPath.localPath)
            || IsScriptInput(change.assetPath)
            || IsScriptInput(change.previousAssetPath.GetValueOrDefault())
            || change.kind is AssetChangeKind.Moved or AssetChangeKind.Removed or AssetChangeKind.Added
        ))) {
            return;
        }
        // Whole-tree refreshes can contain only a catalog status change. Compare committed
        // identities in both directions to catch removed files and renamed directories too.
        Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)> next = CaptureInputs();
        ScriptReloadRequest request = ScriptReloadRequest.None;
        foreach (AssetPath path in next.Keys.Union(m_inputs.Keys))
        {
            if (next.TryGetValue(path, out var current) && m_inputs.TryGetValue(path, out var previous) && current == previous)
            {
                continue;
            }
            if (path.source != AssetSourceID.project)
            {
                request = ScriptReloadRequest.ReloadPlugins;
                break;
            }
            request = ScriptReloadRequest.Recompile;
        }
        m_inputs = next;
        if (request != ScriptReloadRequest.None)
        {
            QueueReload(request);
        }
    }

    private Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)> CaptureInputs()
    {
        var inputs = new Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)>();
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (IsScriptInput(path))
            {
                inputs[path] = m_assets.TryGetInfo(path, out AssetInfo? info) && info is not null
                               ? (info.persistentID, info.artifactKey, info.status)
                               : default;
            }
        }
        return inputs;
    }

    private void OnSourceMountsChanged()
    {
        if (m_disposed || !m_options.autoCompile || m_publishingGeneration)
        {
            return;
        }
        m_inputs = CaptureInputs();
        if (m_plugins.hasPendingActivation)
        {
            return;
        }
        QueueReload(ScriptReloadRequest.ReloadPlugins);
    }

    private IAssemblyUnloadProbe PublishGeneration(AssemblyReloadSession reload)
    {
        // Catalog republication belongs to this candidate, not to a new source edit. Only this
        // synchronous notification is suppressed; actual source edits and explicit requests stay queued.
        m_publishingGeneration = true;
        try
        {
            return m_reloads.Execute(reload, m_plugins.CreateReloadChange());
        }
        finally
        {
            m_publishingGeneration = false;
        }
    }

    private void OnPluginActivationCandidateChanged()
    {
        if (m_disposed || !m_options.autoCompile)
        {
            return;
        }
        QueueReload(ScriptReloadRequest.ReloadPlugins);
    }

    private void SetCompilationProgress(
        float fraction,
        string stage,
        long? operationID = null,
        bool cancellationRequested = false,
        bool isCompilerUpdate = false,
        bool canCancel = false
    ) {
        lock (m_sync)
        {
            ScriptReloadProgress current = m_progress;
            if (m_disposed || (operationID is long expected && expected != current.operationID))
            {
                return;
            }
            if (isCompilerUpdate && (!m_acceptCompilerProgress || current.cancellationRequested))
            {
                return;
            }
            Volatile.Write(
                ref m_progress,
                new ScriptReloadProgress(
                    current.operationID,
                    Math.Clamp(fraction, 0f, 1f),
                    stage,
                    current.cancellationRequested || cancellationRequested,
                    m_activeCompilationCancellation is not null && m_activeProgressOperation == current.operationID
                    && (canCancel || isCompilerUpdate) && !current.cancellationRequested && !cancellationRequested
                )
            );
        }
    }

    private void QueueReload(
        ScriptReloadRequest request,
        bool skipDebounce = false
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (request > m_requestedReload)
            {
                m_requestedReload = request;
            }
            m_compileWithoutDebounce |= skipDebounce;
            m_lastCompileRequestTimestamp = Environment.TickCount64;
            Volatile.Write(
                ref m_progress,
                new ScriptReloadProgress(
                    ++m_progressOperation,
                    0f,
                    m_requestedReload switch
                    {
                        ScriptReloadRequest.ReloadPlugins => "Plugin and scripting reload queued.",
                        ScriptReloadRequest.ReloadScripting => "Full scripting reload queued.",
                        _ => "Scripting recompile queued."
                    },
                    false
                )
            );
        }
    }

    private ReloadPlan SelectReloadPlan(PendingReload pending)
    {
        if (pending.unavailability is not null)
        {
            return new ReloadPlan([], pending.unavailability.removedModuleNames);
        }

        IReadOnlyList<ScriptModuleDeployment> requests = pending.compilation.moduleDeployments;
        string[] candidatePlugins = requests
            .Where(static request => request.domain == AssemblyDomain.InnoPlugin)
            .Select(static request => request.moduleName)
            .ToArray();
        string[] removedPlugins = pending.request == ScriptReloadRequest.ReloadPlugins
                                  ? m_pluginModules.Keys.Except(candidatePlugins, StringComparer.Ordinal).ToArray()
                                  : [];
        if (m_runtimeScriptModule is null || m_editorScriptModule is null
            || candidatePlugins.Any(plugin => !m_pluginModules.ContainsKey(plugin))
        ) {
            return new ReloadPlan(requests, removedPlugins);
        }
        if (pending.request == ScriptReloadRequest.ReloadPlugins)
        {
            return new ReloadPlan(requests, removedPlugins);
        }
        if (pending.request == ScriptReloadRequest.ReloadScripting)
        {
            return new ReloadPlan(
                requests.Where(static request => request.domain == AssemblyDomain.InnoScripting).ToArray(),
                []
            );
        }
        if (string.Equals(
            pending.compilation.outputDirectory,
            activeCompilation?.outputDirectory,
            StringComparison.OrdinalIgnoreCase
        )) {
            return new ReloadPlan([], []);
        }

        HashSet<string> compiled = pending.compilation.compiledAssemblyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> selected = requests
            .Where(request => (
                GetOwnedAssemblyNames(request).Any(compiled.Contains)
                || !m_activeModuleFingerprints.TryGetValue(request.moduleName, out string? activeFingerprint)
                || !string.Equals(ComputeRequestFingerprint(request), activeFingerprint, StringComparison.Ordinal)
            ))
            .Select(static request => request.moduleName)
            .ToHashSet(StringComparer.Ordinal);
        if (selected.Any(name => requests.Any(request => (
            request.domain == AssemblyDomain.InnoPlugin
            && string.Equals(request.moduleName, name, StringComparison.Ordinal)
        )))
        ) {
            bool changed;
            do
            {
                changed = false;
                foreach (ScriptModuleDeployment request in requests.Where(static request => (
                    request.domain == AssemblyDomain.InnoPlugin
                ))
                ) {
                    if (!selected.Contains(request.moduleName) && request.upstreamModuleNames.Any(selected.Contains))
                    {
                        changed |= selected.Add(request.moduleName);
                    }
                }
            }
            while (changed);
            selected.UnionWith(
                requests
                    .Where(static request => request.domain == AssemblyDomain.InnoScripting)
                    .Select(static request => request.moduleName)
            );
        }
        // Closed generic editor extensions over project runtime types can create CLR loader
        // allocator dependencies in both directions even though assembly references are one-way.
        // Project scripts therefore retire as one authoring generation, preserving scene state
        // through the same candidate transaction used for runtime-source changes.
        if (requests.Any(request => (
            request.domain == AssemblyDomain.InnoScripting
            && selected.Contains(request.moduleName)
        ))
        ) {
            selected.UnionWith(
                requests
                    .Where(static request => request.domain == AssemblyDomain.InnoScripting)
                    .Select(static request => request.moduleName)
            );
        }
        return new ReloadPlan(requests.Where(request => selected.Contains(request.moduleName)).ToArray(), []);
    }

    private void RefreshModuleHandles()
    {
        IReadOnlyList<AssemblyModuleInfo> modules = m_modules.modules;
        m_pluginModules.Clear();
        foreach (AssemblyModuleInfo module in modules.Where(static module => (
            module.domain == AssemblyDomain.InnoPlugin
            && module.moduleName.StartsWith("Plugin.", StringComparison.Ordinal)
        ))
        ) {
            m_pluginModules.Add(module.moduleName, module.handle);
        }
        m_runtimeScriptModule = modules.SingleOrDefault(static module => module.moduleName == "RuntimeScripts")?.handle;
        m_editorScriptModule = modules.SingleOrDefault(static module => module.moduleName == "EditorScripts")?.handle;
    }

    private void UpdateActiveFingerprints(ReloadPlan plan)
    {
        foreach (string removed in plan.removedModuleNames)
        {
            m_activeModuleFingerprints.Remove(removed);
        }
        foreach (ScriptModuleDeployment request in plan.requests)
        {
            m_activeModuleFingerprints[request.moduleName] = ComputeRequestFingerprint(request);
        }
    }

    private void CompletePendingReload(PendingReload applied)
    {
        lock (m_sync)
        {
            m_activeCompilation = applied.unavailability is null
                                  ? applied.compilation
                                  : null;
            if (ReferenceEquals(m_pendingCompilation, applied))
            {
                m_pendingCompilation = null;
            }
        }
    }

    private PluginUnavailabilityPlan? CapturePluginUnavailabilityPlan()
    {
        if (!m_plugins.hasPendingActivation || m_pluginModules.Count == 0)
        {
            return null;
        }

        HashSet<string> candidatePluginIDs = m_plugins.compilationPlugins
            .Where(static plugin => plugin.containsCode)
            .Select(static plugin => plugin.manifest.pluginId)
            .ToHashSet(StringComparer.Ordinal);
        HashSet<string> removedModuleNames = m_plugins.activePlugins
            .Where(static plugin => plugin.containsCode)
            .Where(plugin => !candidatePluginIDs.Contains(plugin.manifest.pluginId))
            .Select(static plugin => "Plugin." + plugin.manifest.pluginId)
            .Where(m_pluginModules.ContainsKey)
            .ToHashSet(StringComparer.Ordinal);
        if (removedModuleNames.Count == 0)
        {
            return null;
        }

        AssemblyModuleInfo[] activeModules = m_modules.modules.ToArray();
        bool changed;
        do
        {
            changed = false;
            foreach (AssemblyModuleInfo module in activeModules)
            {
                if (removedModuleNames.Contains(module.moduleName)
                    || !module.upstreamModuleNames.Any(removedModuleNames.Contains)
                ) {
                    continue;
                }
                changed |= removedModuleNames.Add(module.moduleName);
            }
        }
        while (changed);

        return new PluginUnavailabilityPlan(
            removedModuleNames
                .OrderBy(static moduleName => moduleName, StringComparer.Ordinal)
                .ToArray()
        );
    }

    private void ThrowIfFaultedLocked()
    {
        if (m_modules.generations.state == GenerationState.Faulted)
        {
            throw new InvalidOperationException("The generation owner is Faulted; restart the host.", m_modules.generations.failure);
        }
    }

    private bool IsScriptInput(AssetPath path)
    {
        string? extension = Path.GetExtension(path.localPath);
        return path.isValid
               && extension is not null
               && (extension.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                   || extension.Equals(".iasmdef", StringComparison.OrdinalIgnoreCase)
                   || extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                   || m_compiler.presentationSourceExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> GetOwnedAssemblyNames(ScriptModuleDeployment request)
        => new[] { request.mainAssemblyPath }
            .Concat(request.preloadAssemblyPaths)
            .Select(static path => AssemblyName.GetAssemblyName(path).Name ?? string.Empty);

    private static string ComputeRequestFingerprint(ScriptModuleDeployment request)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string path in new[] { request.mainAssemblyPath }
            .Concat(request.preloadAssemblyPaths)
            .OrderBy(static value => value, StringComparer.OrdinalIgnoreCase)
        ) {
            byte[] name = Encoding.UTF8.GetBytes(Path.GetFileName(path));
            hash.AppendData(name);
            hash.AppendData(File.ReadAllBytes(path));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private sealed record PendingReload(
        ScriptCompilationResult compilation,
        ScriptReloadRequest request,
        long operationID,
        PluginUnavailabilityPlan? unavailability = null
    );

    private sealed record PluginUnavailabilityPlan(IReadOnlyList<string> removedModuleNames);

    private sealed record ReloadPlan(
        IReadOnlyList<ScriptModuleDeployment> requests,
        IReadOnlyList<string> removedModuleNames
    );

    private sealed class ScriptProgressObserver(Action<float, string> report) : IProgress<ScriptCompilationProgress>
    {
        /// <summary>
        /// Publishes one progress update to the receiving workflow.
        /// </summary>
        /// <param name="value">
        /// The concrete value read or transformed by this operation.
        /// </param>
        public void Report(ScriptCompilationProgress value) => report(value.fraction, value.stage);
    }

    private enum ScriptReloadRequest
    {
        None,
        Recompile,
        ReloadScripting,
        ReloadPlugins
    }
}
