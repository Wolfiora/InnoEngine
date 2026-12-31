using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Jobs;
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

    private readonly object m_sync = new();
    private readonly AssetPipeline m_assets;
    private readonly ScriptCompiler m_compiler;
    private readonly ModuleHost m_modules;
    private readonly DiagnosticHub m_diagnostics;
    private readonly DiagnosticSource m_activationSource;
    private readonly DiagnosticReporter m_activationDiagnostics;
    private readonly ScriptReloadOptions m_options;
    private readonly PluginEnvironment m_plugins;
    private readonly IScriptReloadCoordinator m_reloads;
    private readonly ScriptAuthoringSession m_authoring;
    private readonly SemaphoreSlim m_compileGate = new(1, 1);
    private readonly CancellationTokenSource m_lifetimeCancellation = new();

    private readonly TaskCompletionSource<Exception?> m_disposalCompleted = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    private readonly CancellationToken m_lifetimeToken;
    private ScriptCodeDeployment[] m_activeModules = [];
    private ScriptCompilationResult? m_deployment;
    private string? m_recoveredFingerprint;
    private Task m_discard = Task.CompletedTask;
    private Task<ScriptAuthoringSession.Worker>? m_staging;
    private PendingReload? m_stagingRequest;
    private CancellationTokenSource? m_stagingCancellation;
    private CancellationTokenSource? m_activeCompilationCancellation;
    private ScriptCompilationResult? m_activeCompilation;
    private PendingReload? m_pendingCompilation;
    private ScriptCompilationResult? m_lastCompilation;
    private ScriptReloadProgress m_progress = new(0, 0f, "Waiting for script changes.", false);
    private long m_progressOperation;
    private long m_activeProgressOperation;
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
    /// <param name="reloads">
    /// The host-owned coordinator that commits dependent state together with script generations.
    /// </param>
    /// <param name="diagnostics">
    /// The host-owned diagnostic hub. This reload host owns and retires its activation reporter.
    /// </param>
    /// <param name="authoring">
    /// The worker session owned by this reload host.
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
        IScriptReloadCoordinator reloads,
        DiagnosticHub diagnostics,
        ScriptAuthoringSession authoring
    ) {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(reloads);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(authoring);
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
        m_assets = assets;
        m_compiler = compiler;
        m_plugins = plugins;
        m_modules = modules;
        m_reloads = reloads;
        m_authoring = authoring;
        m_options = options;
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
    /// Gets the host-owned authoring connection for detached queries and worker diagnostics.
    /// </summary>
    public ScriptAuthoringSession authoring => m_authoring;

    /// <summary>
    /// Gets asynchronous process exit and artifact release evidence.
    /// </summary>
    public Task retirement
    {
        get
        {
            lock (m_sync)
            {
                return m_discard.IsCompletedSuccessfully ? m_authoring.retirement : WaitForDiscardAsync(m_discard);
            }
        }
    }

    /// <summary>
    /// Gets whether the generation coordinator or worker retirement has failed.
    /// </summary>
    public bool isFaulted
    {
        get
        {
            lock (m_sync)
            {
                // Frame polling must not attach another waiter to a pending discard.
                return m_modules.generations.state == GenerationState.Faulted
                       || m_discard.IsFaulted
                       || m_authoring.retirement.IsFaulted;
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
                bool hasActiveScripting = m_deployment is not null;
                m_requestedReload = m_plugins.hasPendingActivation
                                    ? ScriptReloadRequest.ReloadPlugins
                                    : hasActiveScripting
                                      ? ScriptReloadRequest.Changes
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
            cancellation = m_stagingCancellation ?? m_activeCompilationCancellation;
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
    /// Queues a fresh scripting generation for the project and enabled plugins. A successful publication replaces
    /// the isolated worker even when the compiler can reuse every assembly. Plugin settings are preserved.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void ReloadScripting() => QueueReload(ScriptReloadRequest.ReloadScripting, skipDebounce: true);

    /// <summary>
    /// Drains committed source changes on the asset owner thread even when admission is deferred.
    /// </summary>
    public void ReconcileInputs()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_authoring.TakeStopError() is { } stopError)
        {
            m_activationDiagnostics.Publish(new Diagnostic("INNO-EXT-STOP", stopError, DiagnosticSeverity.Error, semanticID: "authoring"));
        }
        if (m_authoring.TakeUpdateFailure() is { } failure)
        {
            bool recover = failure.fingerprint is { } fingerprint && fingerprint != m_recoveredFingerprint
                           && !isFaulted && !isCompilationPending && !isCompiling;
            if (recover)
            {
                m_recoveredFingerprint = failure.fingerprint;
                RequestCompilation();
            }
            m_activationDiagnostics.Publish(
                new Diagnostic(
                    "INNO-EXT-UPDATE",
                    recover ? failure.message + " Restarting the authoring worker once." : failure.message,
                    DiagnosticSeverity.Error,
                    semanticID: "authoring"
                )
            );
        }
        if (m_assets.isInitialized && m_options.autoCompile)
        {
            m_assets.Update();
        }
    }

    /// <summary>
    /// Checks the current script inputs and publishes a replacement only when the deployment changed
    /// or the previous worker is unavailable. Retains the active plugin selection.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the manager has been disposed.
    /// </exception>
    public void RequestCompilation() => QueueReload(ScriptReloadRequest.Changes, skipDebounce: true);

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
        bool refreshInputs;
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (!CanStartCompilationLocked())
            {
                compilation = null;
                return false;
            }
            // Only a debounced source change already has the observer's committed input baseline.
            refreshInputs = m_compileWithoutDebounce || m_requestedReload != ScriptReloadRequest.Changes;
        }
        if (m_assets.isInitialized)
        {
            // Fold asset notifications into the request that will capture their inputs.
            m_assets.Update();
            if (refreshInputs)
            {
                m_inputs = CaptureInputs();
            }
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
    /// Advances a live replacement on the owner thread while keeping the authoring generation pinned.
    /// </summary>
    /// <param name="session">
    /// The published Play session bound to this project.
    /// </param>
    /// <param name="compilation">
    /// The exact completed result returned by <see cref="TryCompilePending"/>.
    /// </param>
    /// <returns>
    /// The publication outcome. Revisit a preparing candidate at the next owner boundary.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The session belongs to another project, has a conflicting preparation or cannot publish the requested generation.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The current request was canceled before publication.
    /// </exception>
    public ScriptExecutionPublication ApplyPendingExecution(
        ScriptExecutionSession session,
        ScriptCompilationResult compilation
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(compilation);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (Path.GetRelativePath(m_compiler.projectDirectory, session.projectDirectory) != ".")
        {
            throw new InvalidOperationException("The Play session belongs to another project.");
        }

        PendingReload? pending = null;
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            if (m_requestedReload == ScriptReloadRequest.None
                && !isCompiling
                && ReferenceEquals(m_lastCompilation, compilation)
            ) {
                if (m_progress.cancellationRequested)
                {
                    throw new OperationCanceledException("The Play compilation was canceled.");
                }
                if (!compilation.success) return ScriptExecutionPublication.Failed;
                pending = m_pendingCompilation;
            }
        }

        if (pending is not null && ReferenceEquals(pending.compilation, compilation))
        {
            // Content capture runs on the owner thread and can itself enqueue a newer request.
            if (session.isEditingProperties)
            {
                return ScriptExecutionPublication.Preparing;
            }
            if (!session.isPreparing)
            {
                SetCompilationProgress(STAGING_PROGRESS, "Preparing Play generation...", pending.operationID);
                session.Prepare(compilation);
            }
            else if (!ReferenceEquals(session.pendingCompilation, compilation))
            {
                throw new InvalidOperationException("Another compilation owns the Play candidate.");
            }

            lock (m_sync)
            {
                if (ReferenceEquals(m_pendingCompilation, pending) && pending.operationID == m_progress.operationID
                    && m_requestedReload == ScriptReloadRequest.None && !isCompiling
                ) {
                    if (!session.AdvancePublication().IsPublished()) return ScriptExecutionPublication.Preparing;

                    m_pendingCompilation = null;
                    SetCompilationProgress(1f, "Play generation published.", pending.operationID);
                    return ScriptExecutionPublication.Published;
                }
            }
        }

        // A delayed callback may only retire its own candidate.
        if (ReferenceEquals(session.pendingCompilation, compilation) && !session.Discard(wait: false))
        {
            return ScriptExecutionPublication.Preparing;
        }
        return ScriptExecutionPublication.Superseded;
    }

    /// <summary>
    /// Starts isolated staging before entering the frame boundary for activation.
    /// </summary>
    /// <returns>
    /// Completion of validation for this candidate. A completed task requires no further staging.
    /// </returns>
    public Task PreparePendingReloadAsync()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        lock (m_sync)
        {
            ThrowIfFaultedLocked();
            PendingReload? pending = m_pendingCompilation;
            if (pending is null || m_requestedReload != ScriptReloadRequest.None)
            {
                return Task.CompletedTask;
            }
            if (m_staging is not null && ReferenceEquals(m_stagingRequest, pending))
            {
                return m_staging;
            }
            DiscardStaging();
            ReloadPlan plan = SelectReloadPlan(pending);
            if (plan.requests.Count == 0 && plan.removedModuleNames.Count == 0)
            {
                return Task.CompletedTask;
            }
            ScriptCompilationResult deployment = pending.unavailability is null
                                                 ? pending.compilation
                                                 : m_deployment ?? throw new InvalidOperationException("No previous deployment.");
            m_stagingCancellation = CancellationTokenSource.CreateLinkedTokenSource(m_lifetimeToken);
            CancellationToken token = m_stagingCancellation.Token;
            SetCompilationProgress(STAGING_PROGRESS, "Staging authoring worker...", pending.operationID, canCancel: true);
            m_authoring.PublishInputs(m_assets);
            m_stagingRequest = pending;
            m_staging = JobResourceManager.instance.RunIOAsync(
                () => m_authoring.StageAsync(deployment, plan.requests, token),
                token
            );
            return m_staging;
        }
    }

    /// <summary>
    /// Publishes a validated authoring worker at the host frame boundary.
    /// </summary>
    /// <returns>
    /// Whether this call replaced a worker.
    /// </returns>
    public bool ApplyPendingReload()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ScriptAuthoringSession.Worker? worker = null;
        try
        {
            PreparePendingReloadAsync().GetAwaiter().GetResult();
            lock (m_sync)
            {
                PendingReload? pending = m_pendingCompilation;
                if (pending is null || m_requestedReload != ScriptReloadRequest.None)
                {
                    if (pending is not null && pending.request > m_requestedReload)
                    {
                        m_requestedReload = pending.request;
                    }
                    m_pendingCompilation = null;
                    return false;
                }
                ReloadPlan plan = SelectReloadPlan(pending);
                m_publishingGeneration = true;
                if (m_staging is null)
                {
                    m_plugins.ApplyPendingChange();
                }
                else
                {
                    worker = m_staging.GetAwaiter().GetResult();
                    if (m_progress.cancellationRequested)
                    {
                        throw new OperationCanceledException("The authoring candidate was canceled.");
                    }
                    SetCompilationProgress(MIGRATION_PROGRESS, "Publishing authoring contributions...", pending.operationID);
                    m_authoring.Publish(
                        worker,
                        m_modules.generations,
                        m_assets,
                        m_plugins.CreateReloadChange(),
                        m_reloads,
                        () => (
                            ReferenceEquals(m_stagingRequest, m_pendingCompilation)
                            && m_requestedReload == ScriptReloadRequest.None
                            && m_progress.operationID == pending.operationID
                        )
                    );
                    m_authoring.PublishInputs(m_assets);
                    m_activeModules = plan.requests.ToArray();
                    if (pending.unavailability is null)
                    {
                        m_deployment = pending.compilation;
                    }
                }
                CompletePendingReload(pending);
                SetCompilationProgress(1f, "Authoring contributions published.", pending.operationID);
                ResolveActivationFailures(plan);
                m_reloads.RefreshDiagnostics();
                return worker is not null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (m_sync)
            {
                if (ReferenceEquals(m_pendingCompilation, m_stagingRequest))
                {
                    m_pendingCompilation = null;
                }
            }
            throw;
        }
        catch (Exception exception)
        {
            PublishActivationFailures(exception);
            throw;
        }
        finally
        {
            lock (m_sync)
            {
                m_publishingGeneration = false;
                DiscardStaging();
            }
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
        using IDisposable retention = m_authoring.workerBudget.RetainForProcessAdmission();
        m_compiler.GenerateProjectFiles(compilation);
    }

    /// <summary>
    /// Cancels and waits for active compilation work, stops asset observation and queues worker retirement.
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
                    DiscardStaging();
                    m_authoring.Dispose();
                }
                m_deployment = null;
                m_activeModules = [];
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

    private void DiscardStaging()
    {
        if (m_staging is { } staging)
        {
            m_staging = null;
            m_stagingRequest = null;
            CancellationTokenSource cancellation = m_stagingCancellation!;
            m_stagingCancellation = null;
            Task discard = DiscardAsync(staging, cancellation);
            m_discard = m_discard.IsCompletedSuccessfully ? discard : Task.WhenAll(m_discard, discard);
        }
    }

    private async Task WaitForDiscardAsync(Task discard)
    {
        await discard.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Task retirement = Task.WhenAll(discard, m_authoring.retirement);
        try
        {
            await retirement.ConfigureAwait(false);
        }
        catch when (retirement.Exception is not null)
        {
            throw retirement.Exception.Flatten();
        }
    }

    private async Task DiscardAsync(
        Task<ScriptAuthoringSession.Worker> staging,
        CancellationTokenSource cancellation
    ) {
        try
        {
            if (!staging.IsCompleted)
            {
                cancellation.Cancel();
            }
            ScriptAuthoringSession.Worker worker = await staging.ConfigureAwait(false);
            m_authoring.Discard(worker);
        }
        catch (Exception) when (!staging.IsCompletedSuccessfully)
        {
            // A failed stage releases its own claim and propagates the error through the compilation ticket.
        }
        finally
        {
            cancellation.Dispose();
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
            if (diagnostic.code == "INNO-EXT-UPDATE"
                || diagnostic.semanticID is { } owner && resolved.Contains(owner)
                || diagnostic.origin?.providerID is { } provider && !installed.Contains(provider)
            ) {
                m_activationDiagnostics.Resolve(diagnostic.code, diagnostic.semanticID, diagnostic.objectID);
            }
        }
    }

    private void PublishActivationFailures(Exception exception)
    {
        if (exception is TypeActivationException local)
        {
            TypeActivationFailure owner = local.failure;
            var failure = new AuthoringFailure(
                owner.moduleName,
                owner.assemblyName,
                owner.catalogVersion,
                owner.moduleGeneration,
                owner.typeID,
                owner.affectedTypes,
                local.ToString()
            );
            exception = new AuthoringActivationException(failure);
        }
        if (exception is AuthoringActivationException activation)
        {
            AuthoringFailure failure = activation.failure;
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
                using IDisposable retention = m_authoring.workerBudget.RetainForProcessAdmission();
                // TryCompilePending already reconciled the live catalog. An isolated Plugin
                // generation still owns its own source mounts and artifact leases.
                IAssetSourceSnapshot sources = m_plugins.compilationAssets ?? (IAssetSourceSnapshot)m_assets;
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
                        sourceSnapshot: sources,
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
        if (!m_disposed)
        {
            m_authoring.PublishInputs(m_assets);
        }
        if (m_disposed || !m_options.autoCompile)
        {
            return;
        }
        if (!changeSet.changes.Any(change => (
            !change.assetPath.isValid
            || string.IsNullOrEmpty(change.assetPath.localPath)
            || IsScriptInput(change.assetPath)
            || IsScriptInput(change.previousAssetPath.GetValueOrDefault())
            || change.assetPath.localPath.EndsWith(".imeta", StringComparison.OrdinalIgnoreCase)
            || change.kind is AssetChangeKind.Moved or AssetChangeKind.Removed or AssetChangeKind.Added
        ))) {
            return;
        }
        // Whole-tree refreshes can contain only a catalog status change. Compare committed
        // identities in both directions to catch removed files and renamed directories too.
        AssetPath? edited = changeSet.changes is [{ kind: AssetChangeKind.Modified } change] && IsScriptInput(change.assetPath)
                            ? change.assetPath
                            : null;
        Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)> next = CaptureInputs(edited);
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
            request = ScriptReloadRequest.Changes;
        }
        m_inputs = next;
        if (request != ScriptReloadRequest.None)
        {
            QueueReload(request);
        }
    }

    private Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)> CaptureInputs(AssetPath? edited = null)
    {
        var inputs = new Dictionary<AssetPath, (Guid id, AssetArtifactKey key, AssetImportStatus status)>();
        foreach (AssetFileEntry entry in m_assets.GetFileSystemEntries(includeDirectories: false))
        {
            AssetPath path = entry.assetPath;
            if (IsScriptInput(path))
            {
                // A path lookup reopens its sidecar. For an isolated edit, read other inputs from the
                // committed catalog by identity so dependent artifact and status changes still count.
                if (edited is not null && path != edited.Value
                    && m_inputs.TryGetValue(path, out var prior) && prior.id != Guid.Empty
                    && m_assets.TryGetInfo(prior.id, out AssetInfo? current) && current?.assetPath == path
                ) {
                    inputs[path] = (current.persistentID, current.artifactKey, current.status);
                }
                else
                {
                    inputs[path] = m_assets.TryGetInfo(path, out AssetInfo? info) && info is not null
                                   ? (info.persistentID, info.artifactKey, info.status)
                                   : default;
                }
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
                    (m_activeCompilationCancellation is not null || m_stagingCancellation is not null)
                    && m_activeProgressOperation == current.operationID
                    && (canCancel || isCompilerUpdate) && !current.cancellationRequested && !cancellationRequested,
                    m_stagingCancellation is not null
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
            // A newer edit can supersede staged artifacts without canceling an explicit restart.
            if (!m_publishingGeneration && m_pendingCompilation is { } pending && pending.request > request)
            {
                request = pending.request;
            }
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
                        ScriptReloadRequest.ReloadScripting => "Script reload queued.",
                        _ => "Checking script changes."
                    },
                    false
                )
            );
        }
    }

    private ReloadPlan SelectReloadPlan(PendingReload pending)
    {
        if (pending.unavailability is { } unavailable)
        {
            return new ReloadPlan(
                m_activeModules.Where(module => !unavailable.removedModuleNames.Contains(module.moduleName)).ToArray(),
                unavailable.removedModuleNames
            );
        }
        ScriptCompilationResult candidate = pending.compilation;
        if (pending.request == ScriptReloadRequest.Changes && activeCompilation?.outputDirectory == candidate.outputDirectory
            && m_deployment is not null && m_authoring.processID.HasValue
        ) {
            return new ReloadPlan([], []);
        }
        string[] removed = m_activeModules.Select(static module => module.moduleName)
            .Except(candidate.moduleDeployments.Select(static module => module.moduleName), StringComparer.Ordinal)
            .ToArray();
        return new ReloadPlan(candidate.moduleDeployments, removed);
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
        if (!m_plugins.hasPendingActivation || m_activeModules.Length == 0)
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
            .Where(name => m_activeModules.Any(module => module.moduleName == name))
            .ToHashSet(StringComparer.Ordinal);
        if (removedModuleNames.Count == 0)
        {
            return null;
        }

        bool changed;
        do
        {
            changed = false;
            foreach (ScriptCodeDeployment module in m_activeModules)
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
        if (isFaulted)
        {
            throw new InvalidOperationException(
                "The generation owner is Faulted; restart the host.",
                retirement.Exception ?? m_modules.generations.failure
            );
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

    private sealed record PendingReload(
        ScriptCompilationResult compilation,
        ScriptReloadRequest request,
        long operationID,
        PluginUnavailabilityPlan? unavailability = null
    );

    private sealed record PluginUnavailabilityPlan(IReadOnlyList<string> removedModuleNames);

    private sealed record ReloadPlan(
        IReadOnlyList<ScriptCodeDeployment> requests,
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
        Changes,
        ReloadScripting,
        ReloadPlugins
    }
}
