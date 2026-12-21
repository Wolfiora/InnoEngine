using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Plugins.Authoring;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting;

/// <summary>
/// Owns script compilation and activation for one editor project.
/// </summary>
[EditorModule("editor-scripting", order = 100)]
internal sealed class EditorScripting : EditorModule, IEditorLiveCompilation, IEditorAuthoring
{
    internal const string MAIN_MENU_AREA = "editor/main-menu";
    internal const string RELOAD_SCRIPTING = "scripting/reload";
    internal const string RELOAD_PLUGINS = "scripting/reload-plugins";

    private AssetPipeline m_assets = default!;
    private ModuleHost m_modules = default!;
    private PluginEnvironment m_plugins = default!;
    private EditorReloadCoordinator m_reloads = default!;
    private ScriptCompiler m_compiler = default!;
    private ScriptAuthoringSession m_authoring = default!;
    private EditorJobStatistics m_jobs = default!;
    private Logger m_log = default!;
    private DiagnosticHub m_diagnostics = default!;
    private ScriptDiagnosticPublisher m_reports = default!;
    private ScriptReloadHost? m_manager;
    private ExecutionRegistration? m_binding;
    private bool m_stopping;
    private bool m_refreshAuthoring;
    private bool m_waitForScriptExit;
    private Task<ScriptCompilationResult>? m_compilation;
    private ScriptCompilationTicket? m_compilationTicket;
    private ScriptCompilationTicket? m_currentTicket;
    private Task m_playRetirement = Task.CompletedTask;
    private LiveProjection? m_liveProjection;
    private bool m_blockFollowingUpdates;
    private bool m_hideCompilationOnNextUpdate;
    private bool m_showCompilation;
    private bool m_reportedReloadWait;
    private string? m_activationFailure;
    private long m_nextRequestID;

    /// <summary>
    /// Gets whether blocks following updates is enabled for this implementation.
    /// </summary>
    public override bool blocksFollowingUpdates => m_blockFollowingUpdates;

    /// <inheritdoc/>
    public ScriptAuthoringSession authoring
    {
        get
        {
            ObjectDisposedException.ThrowIf(m_stopping, this);
            return m_authoring;
        }
    }

    /// <inheritdoc/>
    public bool requiresExclusiveProgress
        => m_binding is not null
           ? m_compilation is not null && isCompiling
           : isCompiling && (m_compilation is not null || m_liveProjection is not null || m_hideCompilationOnNextUpdate)
             && m_reloads.CanActivateReload(out _);

    /// <summary>
    /// Gets the current lifecycle state observed by callers.
    /// </summary>
    public EditorScriptCompilationState state
    {
        get
        {
            ScriptReloadHost? manager = m_manager;
            if (manager is null)
            {
                return EditorScriptCompilationState.Initializing;
            }
            if (manager.isFaulted)
            {
                return EditorScriptCompilationState.Failed;
            }
            if (isCompiling)
            {
                return EditorScriptCompilationState.Compiling;
            }
            if (m_activationFailure is not null || workerUnavailable)
            {
                return EditorScriptCompilationState.Failed;
            }
            return manager.lastCompilation switch
            {
                { success: true } => EditorScriptCompilationState.Ready,
                { success: false } => EditorScriptCompilationState.Failed,
                _ => EditorScriptCompilationState.Initializing
            };
        }
    }

    /// <summary>
    /// Gets the current compiler progress.
    /// </summary>
    public EditorScriptCompilationProgress progress
    {
        get
        {
            ScriptReloadProgress? current = m_manager?.progress;
            string message = m_activationFailure ?? (m_binding is null && !m_reloads.CanActivateReload(out string? reason)
                                                     ? reason ?? "Waiting for Play Mode to stop."
                                                     : current?.stage ?? "Initializing project scripting.");
            if (m_manager?.isCompilationTakingLong == true && m_activationFailure is null)
            {
                message = $"Long-running compilation ({m_manager.compilationElapsed.TotalSeconds:F1}s). {message}";
            }
            return new(
                current?.operationID ?? 0,
                current?.fraction ?? 0f,
                message,
                current?.cancellationRequested ?? false,
                current?.canCancel ?? false,
                isCompiling && current?.isApplying == true
            );
        }
    }

    /// <summary>
    /// Gets the most recently completed compiler result, which may still await activation.
    /// </summary>
    public ScriptCompilationResult? lastCompilation => m_manager?.lastCompilation;

    /// <inheritdoc/>
    public ScriptCompilationResult? authoringCompilation
        => !m_stopping && m_manager is { isFaulted: false } && !isCompiling && !workerUnavailable ? m_manager.activeCompilation : null;

    /// <summary>
    /// Gets the ticket for the newest accepted compilation, or null when idle; rejected requests do not replace it.
    /// </summary>
    public IScriptCompilationTicket? currentTicket => m_currentTicket;

    /// <inheritdoc/>
    public IDisposable BindExecution(ScriptExecutionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (m_binding is not null || session.active is null || !isAvailable)
        {
            throw new InvalidOperationException("Live compilation requires one published execution world.");
        }
        m_binding = new ExecutionRegistration(this, session);
        return m_binding;
    }

    /// <summary>
    /// Creates a compilation ticket for the newest observable source generation.
    /// </summary>
    /// <returns>
    /// A ticket for this request that succeeds only after publication of the accepted generation.
    /// </returns>
    public IScriptCompilationTicket RequestCompilation() => RequestCompilation(static manager => manager.RequestCompilation());

    /// <param name="operationID">
    /// The observed request identity; stale actions are ignored.
    /// </param>
    /// <inheritdoc/>
    public void CancelCompilation(long operationID)
    {
        if (!m_stopping && m_manager?.progress.operationID == operationID)
        {
            m_manager.CancelCompilation(operationID);
        }
    }

    /// <summary>
    /// Gets whether script compilation is currently active.
    /// </summary>
    internal bool isCompiling
        => m_manager?.isFaulted != true && (hasActiveWork || m_manager?.isCompilationPending == true);

    internal bool isAvailable => !m_stopping && m_manager is not null;

    internal bool canReload
        => isAvailable && m_manager is { isFaulted: false } && !hasActiveWork && m_reloads.CanRequestReload(out _);

    internal int? authoringProcessID => m_authoring.processID;

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        AssetPipeline assets = context.services.Get<AssetPipeline>();
        PluginEnvironment plugins = context.services.Get<PluginEnvironment>();
        ModuleHost modules = context.services.Get<ModuleHost>();
        ScriptCompiler compiler = context.services.Get<ScriptCompiler>();
        EditorReloadCoordinator reloads = context.services.Get<EditorReloadCoordinator>();
        LogRouter logs = context.services.Get<LogRouter>();
        DiagnosticHub diagnostics = context.services.Get<DiagnosticHub>();
        ScriptAuthoringSession authoring = context.services.Get<ScriptAuthoringSession>();

        m_reports = new ScriptDiagnosticPublisher(diagnostics);
        m_diagnostics = diagnostics;
        m_assets = assets;
        m_plugins = plugins;
        m_modules = modules;
        m_compiler = compiler;
        m_authoring = authoring;
        m_jobs = new EditorJobStatistics(authoring.workerBudget);
        m_reloads = reloads;
        m_log = logs.CreateLogger<EditorScripting>();
        ObjectDisposedException.ThrowIf(m_stopping, this);

        m_manager = new ScriptReloadHost(
            new ScriptReloadOptions(),
            m_compiler,
            m_assets,
            m_plugins,
            m_modules,
            m_reloads,
            m_diagnostics,
            m_authoring
        );
        m_manager.Start();
        if (m_manager.TryCompilePending(out Task<ScriptCompilationResult>? compilation))
        {
            m_compilation = compilation;
            BeginCompilationTicket();
            m_showCompilation = true;
        }
    }

    /// <summary>
    /// Advances this feature using the current runtime state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnUpdate(EditorContext context)
    {
        m_jobs.Publish(context);
        m_blockFollowingUpdates = false;
        m_manager?.ReconcileInputs();
        if (m_liveProjection is { } projection)
        {
            if (!projection.work.IsCompleted && m_manager?.isCompilationPending == true)
            {
                projection.cancellation.Cancel();
            }
            if (!projection.work.IsCompleted)
            {
                return;
            }
            FinishLiveProjection(projection);
        }
        if (m_hideCompilationOnNextUpdate)
        {
            if (m_waitForScriptExit && !m_authoring.retirement.IsCompleted)
            {
                return;
            }
            m_waitForScriptExit = false;
            m_hideCompilationOnNextUpdate = false;
            m_showCompilation = false;
        }

        if (m_manager?.isFaulted == true || m_playRetirement.IsFaulted)
        {
            Exception? failure = m_manager?.retirement.Exception ?? m_playRetirement.Exception ?? m_modules.generations.failure;
            m_currentTicket?.MarkFailed(null, failure?.Message ?? "Script retirement failed.");
            if (failure is not null && m_activationFailure != failure.Message)
            {
                m_activationFailure = failure.Message;
                m_reports.PublishUnloadFailure(failure);
                m_showCompilation = false;
            }
            return;
        }

        // The live world publishes through its own frame gate. Authoring stays pinned until Play exits.
        if (m_binding is null && !m_reloads.CanActivateReload(out string? waitingReason))
        {
            if (m_manager?.isCompilationPending == true && !m_reportedReloadWait)
            {
                m_log.Write(LogLevel.Info, "{0}", [waitingReason ?? "Script changes are queued until Play Mode stops."]);
                m_reportedReloadWait = true;
            }

            return;
        }

        m_reportedReloadWait = false;
        if (m_compilation is { IsCompleted: true })
        {
            // Play has its own publication boundary before the viewport reads the generation.
            if (m_binding is not null)
            {
                CompleteCompilation();
            }
            else
            {
                m_reloads.AtFrameBoundary(CompleteCompilation);
            }
        }
        if (m_manager is null || m_compilation is not null || m_liveProjection is not null)
        {
            return;
        }

        if (m_manager.isFaulted)
        {
            return;
        }
        if (m_manager.TryCompilePending(out Task<ScriptCompilationResult>? compilation))
        {
            m_compilation = compilation;
            BeginCompilationTicket();
            m_showCompilation = true;
        }
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context) => DisposeManager();

    internal EditorActionResult Reload(bool plugins)
    {
        IScriptCompilationTicket ticket = plugins
                                          ? RequestCompilation(static manager => manager.ReloadPlugins())
                                          : RequestCompilation(static manager => manager.ReloadScripting());
        if (ticket.isCompleted)
        {
            return EditorActionResult.Failure(EditorActionStatus.Failed, ticket.status);
        }
        if (!plugins) m_waitForScriptExit = true;
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string>
        {
            ["requestID"] = ticket.requestID.ToString(CultureInfo.InvariantCulture),
            ["state"] = ticket.state.ToString()
        });
    }

    private bool workerUnavailable
        => m_manager?.activeCompilation is { moduleDeployments.Count: > 0 } && !m_authoring.processID.HasValue;

    private bool hasActiveWork
        => m_showCompilation || m_compilation is not null
           || m_liveProjection is not null || m_manager?.isCompiling == true;

    private IScriptCompilationTicket RequestCompilation(Action<ScriptReloadHost> request)
    {
        var ticket = new ScriptCompilationTicket(++m_nextRequestID, "Script compilation is queued.");
        ScriptReloadHost? manager = m_manager;
        if (m_stopping)
        {
            ticket.MarkFailed(result: null, "Project scripting has stopped.");
            return ticket;
        }
        if (!m_reloads.CanRequestReload(out string? reason))
        {
            ticket.MarkFailed(result: null, reason ?? "Stop Play Mode before requesting compilation.");
            return ticket;
        }

        if (manager is null || manager.isFaulted)
        {
            ticket.MarkFailed(
                result: null,
                manager?.isFaulted == true ? "Generation retirement failed. Restart the host before requesting compilation." : "Project scripting is not available."
            );
            return ticket;
        }

        m_currentTicket?.MarkSuperseded();
        m_currentTicket = ticket;
        QueueReload(request);
        return ticket;
    }

    private void CompleteCompilation()
    {
        Task<ScriptCompilationResult>? compilation = m_compilation;
        if (m_stopping || compilation is null || !compilation.IsCompleted || m_manager is null)
        {
            return;
        }
        if (m_binding is null && !m_reloads.CanActivateReload(out _))
        {
            return;
        }
        ScriptCompilationTicket? ticket = m_compilationTicket;
        bool preparing = false;
        try
        {
            ScriptCompilationResult result = compilation.GetAwaiter().GetResult();
            if (m_binding?.session is { } execution)
            {
                ScriptExecutionPublication publication = m_manager.ApplyPendingExecution(execution, result);
                if (publication == ScriptExecutionPublication.Preparing)
                {
                    preparing = true;
                    return;
                }
                if (publication == ScriptExecutionPublication.Superseded)
                {
                    _ = WaitForLatestInputs(ticket);
                    return;
                }
                m_reports.PublishCompilation(result);
                if (publication == ScriptExecutionPublication.Failed)
                {
                    m_plugins.RollbackPending();
                    ticket?.MarkFailed(result, "Compilation failed. Play continues with the published generation.");
                    return;
                }
                m_refreshAuthoring = true;
                m_activationFailure = null;
                m_reports.ClearReload();
                // Project only frozen compiler inputs. Keep the first frame free of IDE file IO.
                var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Task work = GenerateLiveProjectionAsync(result, cancellation.Token);
                m_playRetirement = m_playRetirement.IsCompletedSuccessfully
                                   ? execution.retirement
                                   : Task.WhenAll(m_playRetirement, execution.retirement);
                m_liveProjection = new LiveProjection(ticket, result, cancellation, work);
                return;
            }
            // Authoring activation can be deferred until after other features have committed new inputs.
            m_manager.ReconcileInputs();
            if (WaitForLatestInputs(ticket))
            {
                return;
            }
            if (!m_manager.PreparePendingReloadAsync().IsCompleted)
            {
                preparing = true;
                return;
            }
            m_reports.PublishCompilation(result);
            if (result.success)
            {
                m_blockFollowingUpdates = true;
                bool activated = m_manager.ApplyPendingReload();
                if (!activated && m_manager.isCompilationPending)
                {
                    _ = WaitForLatestInputs(ticket);
                    return;
                }

                m_activationFailure = null;
                m_reports.ClearReload();
                FinishCompletion(
                    new PendingCompletion(ticket, result, true, "Script generation compiled and published.")
                );
            }
            else
            {
                bool activatedUnavailableGeneration = m_manager.ApplyPendingReload();
                if (activatedUnavailableGeneration)
                {
                    m_blockFollowingUpdates = true;
                    m_activationFailure = null;
                    m_reports.ClearReload();
                    FinishCompletion(
                        new PendingCompletion(
                            ticket,
                            result,
                            false,
                            "Script compilation failed after a Plugin availability change; unavailable types were " + "preserved as Missing."
                        )
                    );
                }
                else
                {
                    m_plugins.RollbackPending();
                    _ = GenerateIdeProjection();
                    ticket?.MarkFailed(result, "Script compilation failed; the active generation was retained.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            m_plugins.RollbackPending();
            ticket?.MarkCanceled("Script compilation was canceled; the active generation was retained.");
            m_log.Write(LogLevel.Info, "Script compilation was canceled; the active generation was retained.");
        }
        catch (Exception exception)
        {
            if (!m_manager.isFaulted)
            {
                m_plugins.RollbackPending();
            }
            m_activationFailure = $"Script generation activation failed: {exception.Message}";
            ticket?.MarkFailed(
                compilation.IsCompletedSuccessfully ? compilation.Result : null,
                $"Script generation activation failed: {exception.Message}"
            );
            m_reports.PublishReloadFailure(exception);
            m_log.Write(LogLevel.Error, "Script assembly reload failed: {0}", [exception]);
        }
        finally
        {
            if (!preparing)
            {
                m_compilation = null;
                m_compilationTicket = null;
                m_hideCompilationOnNextUpdate = m_liveProjection is null
                                                && m_manager?.isCompilationPending != true;
            }
        }
    }

    private bool WaitForLatestInputs(ScriptCompilationTicket? ticket)
    {
        if (m_manager?.isCompilationPending != true)
        {
            return false;
        }
        if (ticket is { isCompleted: false } && ReferenceEquals(m_currentTicket, ticket))
        {
            ticket.MarkWaitingForLatestInputs();
        }
        return true;
    }

    // Capture synchronous Jobs admission failures in the projection task after world publication.
    private async Task GenerateLiveProjectionAsync(
        ScriptCompilationResult result,
        CancellationToken cancellationToken
    ) => await JobResourceManager.instance.RunIOAsync(
        () => m_compiler.GenerateProjectFilesAsync(result, cancellationToken),
        cancellationToken
    ).ConfigureAwait(false);

    private void FinishLiveProjection(LiveProjection projection)
    {
        string status = "The requested Play generation was published.";
        try
        {
            projection.work.GetAwaiter().GetResult();
            m_reports.ClearIdeProjection();
        }
        catch (OperationCanceledException) when (m_stopping || m_manager?.isCompilationPending == true)
        {
            status = "The Play generation was published, but IDE project generation was canceled.";
        }
        catch (Exception exception)
        {
            status = "The Play generation was published, but IDE project generation failed.";
            m_reports.PublishIdeProjectionFailure(exception);
            m_log.Write(LogLevel.Warn, "Play IDE project generation failed: {0}", [exception]);
        }
        finally
        {
            projection.cancellation.Dispose();
            m_liveProjection = null;
            m_hideCompilationOnNextUpdate = m_manager?.isCompilationPending != true;
        }
        // Publication already committed. An IDE failure cannot roll back the running world.
        projection.ticket?.MarkSucceeded(projection.result, status);
    }

    private void FinishCompletion(PendingCompletion completion)
    {
        if (completion.succeeded)
        {
            m_assets.CompleteExtensionDiscovery();
        }
        bool projected = GenerateIdeProjection(completion.succeeded ? completion.result : null);
        if (completion.succeeded)
        {
            completion.ticket?.MarkSucceeded(
                completion.result,
                projected ? completion.status : "Script generation published, but IDE project generation failed."
            );
        }
        else
        {
            completion.ticket?.MarkFailed(completion.result, completion.status);
        }
    }

    private bool GenerateIdeProjection(ScriptCompilationResult? compilation = null)
    {
        try
        {
            ScriptReloadHost manager = m_manager ?? throw new InvalidOperationException("Project scripting is not available.");
            manager.GenerateProjectFiles(compilation);
            m_reports.ClearIdeProjection();
            return true;
        }
        catch (Exception exception)
        {
            m_reports.PublishIdeProjectionFailure(exception);
            m_log.Write(LogLevel.Warn, "Script generation activated, but IDE project generation failed: {0}", [exception]);
            return false;
        }
    }

    private void QueueReload(Action<ScriptReloadHost> request)
    {
        ScriptReloadHost? manager = m_manager;
        if (manager is null)
        {
            return;
        }
        request(manager);
        m_hideCompilationOnNextUpdate = false;
        m_showCompilation = true;
    }

    private void BeginCompilationTicket()
    {
        ScriptCompilationTicket? ticket = m_currentTicket;
        if (ticket is null || ticket.state != ScriptCompilationTicketState.Queued)
        {
            return;
        }
        m_compilationTicket = ticket;
        ticket.MarkCompiling("Compiling and validating the requested script generation.");
    }

    private void DisposeManager()
    {
        m_stopping = true;
        if (m_manager is not { } manager) return;

        m_binding?.Dispose();
        if (m_liveProjection is { } projection)
        {
            projection.cancellation.Cancel();
            if (!projection.work.IsCompleted)
            {
                throw new RetirementPendingException("The live script projection is draining.");
            }
            FinishLiveProjection(projection);
        }
        if (m_compilation is { IsCompleted: false })
        {
            manager.CancelCompilation(manager.progress.operationID);
            throw new RetirementPendingException("The active script compilation is draining.");
        }
        manager.Dispose();
        if (!manager.retirement.IsCompleted || !m_playRetirement.IsCompleted)
        {
            throw new RetirementPendingException("Script execution workers are retiring.");
        }
        try
        {
            Task.WhenAll(manager.retirement, m_playRetirement).GetAwaiter().GetResult();
        }
        finally
        {
            m_currentTicket?.MarkCanceled("Project scripting stopped before this request could activate.");
            m_manager = null;
            m_currentTicket = null;
            m_compilation = null;
            m_compilationTicket = null;
            m_hideCompilationOnNextUpdate = false;
            m_showCompilation = false;
            m_blockFollowingUpdates = false;
            m_activationFailure = null;
            m_reports.ClearAll();
        }
    }

    private sealed class ExecutionRegistration : IDisposable
    {
        private EditorScripting? m_owner;

        internal ExecutionRegistration(
            EditorScripting owner,
            ScriptExecutionSession session
        ) {
            m_owner = owner;
            this.session = session;
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            if (m_owner is not { } owner || !ReferenceEquals(owner.m_binding, this) || session is null)
            {
                return;
            }

            // Keep the registration retryable when a candidate is still retiring.
            session.Discard();
            session = null;
            m_owner = null;
            owner.m_binding = null;
            if (owner.m_refreshAuthoring && !owner.m_stopping)
            {
                owner.m_refreshAuthoring = false;
                owner.QueueReload(static manager => manager.RequestCompilation());
            }
        }

        internal ScriptExecutionSession? session { get; private set; }
    }

    private sealed record LiveProjection(
        ScriptCompilationTicket? ticket,
        ScriptCompilationResult result,
        CancellationTokenSource cancellation,
        Task work
    );

    private sealed record PendingCompletion(
        ScriptCompilationTicket? ticket,
        ScriptCompilationResult result,
        bool succeeded,
        string status
    );
}
