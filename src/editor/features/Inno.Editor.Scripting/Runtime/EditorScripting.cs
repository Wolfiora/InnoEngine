using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Jobs;
using Inno.Core.Logging;
using Inno.Core.Settings;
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
[EditorModule("editor-scripting", order: 100)]
internal sealed class EditorScripting : EditorModule, IEditorLiveCompilation
{
    private readonly AssetPipeline m_assets;
    private readonly ModuleHost m_modules;
    private readonly PluginEnvironment m_plugins;
    private readonly ProjectSettingsStore m_settings;
    private readonly EditorReloadCoordinator m_reloads;
    private readonly ScriptCompiler m_compiler;
    private readonly Func<ScriptModuleDeployment, IModuleSource> m_moduleSourceFactory;
    private readonly Logger m_log;
    private readonly DiagnosticHub m_diagnostics;
    private ScriptReloadHost? m_manager;
    private ScriptExecutionSession? m_execution;
    private bool m_refreshAuthoring;
    private Task<ScriptCompilationResult>? m_compilation;
    private ScriptCompilationTicket? m_compilationTicket;
    private ScriptCompilationTicket? m_currentTicket;
    private PendingCompletion? m_pendingCompletion;
    private LiveProjection? m_liveProjection;
    private bool m_blockFollowingUpdates;
    private bool m_hideCompilationOnNextUpdate;
    private bool m_showCompilation;
    private bool m_explicitReloadPending;
    private bool m_reportedReloadWait;
    private string? m_activationFailure;
    private long m_nextRequestID;

    internal EditorScripting(
        AssetPipeline assets,
        PluginEnvironment plugins,
        ModuleHost modules,
        ProjectSettingsStore settings,
        ScriptCompiler compiler,
        EditorReloadCoordinator reloads,
        LogRouter logs,
        DiagnosticHub diagnostics,
        Func<ScriptModuleDeployment, IModuleSource> moduleSourceFactory
    ) {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(plugins);
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(compiler);
        ArgumentNullException.ThrowIfNull(reloads);
        ArgumentNullException.ThrowIfNull(moduleSourceFactory);
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_diagnostics = diagnostics;
        m_assets = assets;
        m_plugins = plugins;
        m_modules = modules;
        m_settings = settings;
        m_compiler = compiler;
        m_moduleSourceFactory = moduleSourceFactory;
        m_reloads = reloads;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<EditorScripting>();
    }

    /// <summary>
    /// Gets whether blocks following updates is enabled for this implementation.
    /// </summary>
    public override bool blocksFollowingUpdates => m_blockFollowingUpdates;

    /// <inheritdoc/>
    public bool requiresExclusiveProgress
        // The workbench must keep its focus while an automatic request is waiting to start.
        => m_execution is null && isCompiling
           && (m_compilation is not null || m_pendingCompletion is not null || m_liveProjection is not null
               || m_manager?.isUnloadVerificationPending == true || m_hideCompilationOnNextUpdate)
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
            if (m_activationFailure is not null)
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
            string message = m_activationFailure ?? (m_execution is null && !m_reloads.CanActivateReload(out string? reason)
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
                current?.canCancel ?? false
            );
        }
    }

    /// <summary>
    /// Gets the most recently completed compiler result, which may still await activation and retirement verification.
    /// </summary>
    public ScriptCompilationResult? lastCompilation => m_manager?.lastCompilation;

    /// <inheritdoc/>
    public ScriptCompilationResult? authoringCompilation
        => m_manager is { isFaulted: false } && !isCompiling ? m_manager.activeCompilation : null;

    /// <summary>
    /// Gets the ticket for the newest accepted compilation, or null when idle; rejected requests do not replace it.
    /// </summary>
    public IScriptCompilationTicket? currentTicket => m_currentTicket;

    /// <inheritdoc/>
    public IDisposable BindExecution(ScriptExecutionSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (m_execution is not null || session.active is null || m_manager is null)
        {
            throw new InvalidOperationException("Live compilation requires one published execution world.");
        }
        m_execution = session;
        return new ExecutionRegistration(this, session);
    }

    /// <summary>
    /// Creates a compilation ticket for the newest observable source generation.
    /// </summary>
    /// <returns>
    /// A ticket for this request that succeeds only after activation and retired-generation verification.
    /// </returns>
    public IScriptCompilationTicket RequestCompilation()
    {
        var ticket = new ScriptCompilationTicket(++m_nextRequestID, "Script compilation is queued.");
        ScriptReloadHost? manager = m_manager;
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
        QueueReload(static value => value.RecompileScripting(), supersedeCurrentTicket: false);
        return ticket;
    }

    /// <param name="operationID">
    /// The observed request identity; stale actions are ignored.
    /// </param>
    /// <inheritdoc/>
    public void CancelCompilation(long operationID)
    {
        if (m_manager?.progress.operationID == operationID)
        {
            m_manager.CancelCompilation(operationID);
        }
    }

    /// <summary>
    /// Gets whether script compilation is currently active.
    /// </summary>
    internal bool isCompiling
        => m_manager?.isFaulted != true && (hasActiveWork || m_manager?.isCompilationPending == true);

    internal bool isAvailable => m_manager is not null;

    // A queued automatic edit waits for focus. An explicit request can promote it in a hidden Editor.
    internal bool canReload => m_manager is { isFaulted: false } && !hasActiveWork && m_reloads.CanRequestReload(out _);

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        m_manager = new ScriptReloadHost(
            new ScriptReloadOptions(),
            m_compiler,
            m_assets,
            m_plugins,
            m_modules,
            m_settings,
            m_reloads,
            m_diagnostics,
            m_moduleSourceFactory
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
        m_blockFollowingUpdates = false;
        m_manager?.ReconcileInputs();
        if (m_liveProjection is { } projection)
        {
            if (!projection.work.IsCompleted && m_manager?.isCompilationPending == true)
            {
                projection.cancellation.Cancel();
            }
            if (!projection.work.IsCompleted || !projection.retirement.IsCompleted)
            {
                return;
            }
            FinishLiveProjection(projection);
        }
        if (m_hideCompilationOnNextUpdate)
        {
            m_hideCompilationOnNextUpdate = false;
            m_showCompilation = false;
        }

        if (m_manager?.isFaulted == true)
        {
            AdvanceUnloadVerification();
            return;
        }

        // The live world publishes through its own frame gate. Authoring stays pinned until Play exits.
        if (m_execution is null && !m_reloads.CanActivateReload(out string? waitingReason))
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
            m_reloads.AtFrameBoundary(CompleteCompilation);
        }
        if (m_manager is null || m_compilation is not null || m_liveProjection is not null)
        {
            return;
        }
        if (m_pendingCompletion is not null || m_manager.isUnloadVerificationPending)
        {
            AdvanceUnloadVerification();
            return;
        }

        if (m_manager.isFaulted)
        {
            return;
        }
        if (m_execution is null && !context.isFocused && !m_explicitReloadPending)
        {
            return;
        }
        if (m_manager.TryCompilePending(out Task<ScriptCompilationResult>? compilation))
        {
            m_explicitReloadPending = false;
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

    /// <summary>
    /// Releases resources retained by this feature after it has stopped.
    /// </summary>
    protected override void OnDispose() => DisposeManager();

    internal void ReloadScripting()
    {
        if (canReload)
        {
            QueueReload(static manager => manager.RecompileScripting(), supersedeCurrentTicket: true);
        }
    }

    internal void ReloadPlugins()
    {
        if (canReload)
        {
            QueueReload(static manager => manager.ReloadPlugins(), supersedeCurrentTicket: true);
        }
    }

    private bool hasActiveWork
        => m_showCompilation || m_compilation is not null || m_pendingCompletion is not null
           || m_liveProjection is not null || m_manager?.isCompiling == true || m_manager?.isUnloadVerificationPending == true;

    private void CompleteCompilation()
    {
        Task<ScriptCompilationResult>? compilation = m_compilation;
        if (compilation is null || !compilation.IsCompleted || m_manager is null)
        {
            return;
        }
        if (m_execution is null && !m_reloads.CanActivateReload(out _))
        {
            return;
        }
        m_manager.ReconcileInputs();
        ScriptCompilationTicket? ticket = m_compilationTicket;
        bool preparing = false;
        try
        {
            ScriptCompilationResult result = compilation.GetAwaiter().GetResult();
            if (WaitForLatestInputs(ticket))
            {
                m_execution?.Discard();
                return;
            }
            if (m_execution is { } execution)
            {
                if (!execution.isPreparing)
                {
                    ScriptDiagnosticPublisher.PublishCompilation(result);
                    if (!result.success)
                    {
                        m_plugins.RollbackPending();
                        ticket?.MarkFailed(result, "Compilation failed. Play continues with the published generation.");
                        return;
                    }
                    execution.Prepare(result);
                }
                if (!execution.TryPublish())
                {
                    preparing = true;
                    return;
                }
                m_refreshAuthoring = true;
                m_activationFailure = null;
                ScriptDiagnosticPublisher.ClearReload();
                // Project only frozen compiler inputs. Keep the first frame free of IDE file IO.
                var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                Task work = JobResourceManager.instance.RunAsync(
                    () => m_compiler.GenerateProjectFiles(result, cancellation.Token),
                    cancellation.Token
                );
                m_liveProjection = new LiveProjection(ticket, result, cancellation, work, execution.retirement);
                return;
            }
            ScriptDiagnosticPublisher.PublishCompilation(result);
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
                ScriptDiagnosticPublisher.ClearReload();
                CompleteAfterRetirement(
                    new PendingCompletion(ticket, result, true, "Script generation compiled, activated, and retired successfully.")
                );
            }
            else
            {
                bool activatedUnavailableGeneration = m_manager.ApplyPendingReload();
                if (activatedUnavailableGeneration)
                {
                    m_blockFollowingUpdates = true;
                    m_activationFailure = null;
                    ScriptDiagnosticPublisher.ClearReload();
                    CompleteAfterRetirement(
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
            ticket?.MarkFailed(ticket.result, $"Script generation activation failed: {exception.Message}");
            ScriptDiagnosticPublisher.PublishReloadFailure(exception);
            m_log.Write(LogLevel.Error, "Script assembly reload failed: {0}", [exception]);
        }
        finally
        {
            if (!preparing)
            {
                m_compilation = null;
                m_compilationTicket = null;
                m_hideCompilationOnNextUpdate = m_pendingCompletion is null
                                                && m_liveProjection is null
                                                && m_manager?.isUnloadVerificationPending != true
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
            m_explicitReloadPending = true;
        }
        return true;
    }

    private void CompleteAfterRetirement(PendingCompletion completion)
    {
        if (m_manager?.isUnloadVerificationPending == true)
        {
            m_pendingCompletion = completion;
            return;
        }

        FinishCompletion(completion);
    }

    private void FinishLiveProjection(LiveProjection projection)
    {
        string status = "The requested Play generation was published.";
        try
        {
            projection.work.GetAwaiter().GetResult();
            ScriptDiagnosticPublisher.ClearIdeProjection();
        }
        catch (OperationCanceledException) when (m_manager?.isCompilationPending == true)
        {
            status = "The Play generation was published, but IDE project generation was canceled.";
        }
        catch (Exception exception)
        {
            status = "The Play generation was published, but IDE project generation failed.";
            ScriptDiagnosticPublisher.PublishIdeProjectionFailure(exception);
            m_log.Write(LogLevel.Warn, "Play IDE project generation failed: {0}", [exception]);
        }
        finally
        {
            projection.cancellation.Dispose();
            m_liveProjection = null;
            m_hideCompilationOnNextUpdate = m_manager?.isCompilationPending != true;
        }
        try
        {
            projection.retirement.GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            m_activationFailure = $"The Play generation was published, but previous worker retirement failed: {exception.Message}";
            ScriptDiagnosticPublisher.PublishReloadFailure(exception);
            projection.ticket?.MarkFailed(projection.result, m_activationFailure);
            return;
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
                projected ? completion.status : "Script generation retired successfully, but IDE project generation failed."
            );
        }
        else
        {
            completion.ticket?.MarkFailed(completion.result, completion.status);
        }
    }

    private void AdvanceUnloadVerification()
    {
        ScriptReloadHost? manager = m_manager;
        if (manager is null || !manager.AdvanceUnloadVerification(out Exception? failure))
        {
            return;
        }
        PendingCompletion? completion = m_pendingCompletion;
        m_pendingCompletion = null;
        if (failure is not null)
        {
            string status = $"Generation retirement failed. Restart the host before Play, Build, Export or reload: {failure.Message}";
            completion?.ticket?.MarkFailed(completion.result, status);
            m_currentTicket?.MarkFailed(completion?.result, status);
            if (m_activationFailure != status)
            {
                ScriptDiagnosticPublisher.PublishUnloadFailure(failure);
            }

            m_activationFailure = status;
            m_showCompilation = false;
            m_hideCompilationOnNextUpdate = false;
            return;
        }

        ScriptDiagnosticPublisher.ClearUnload();
        if (completion is not null)
        {
            FinishCompletion(completion);
        }
        m_hideCompilationOnNextUpdate = true;
    }

    private bool GenerateIdeProjection(ScriptCompilationResult? compilation = null)
    {
        try
        {
            ScriptReloadHost manager = m_manager ?? throw new InvalidOperationException("Project scripting is not available.");
            manager.GenerateProjectFiles(compilation);
            ScriptDiagnosticPublisher.ClearIdeProjection();
            return true;
        }
        catch (Exception exception)
        {
            ScriptDiagnosticPublisher.PublishIdeProjectionFailure(exception);
            m_log.Write(LogLevel.Warn, "Script generation activated, but IDE project generation failed: {0}", [exception]);
            return false;
        }
    }

    private void QueueReload(
        Action<ScriptReloadHost> request,
        bool supersedeCurrentTicket
    ) {
        ScriptReloadHost? manager = m_manager;
        if (manager is null)
        {
            return;
        }
        if (supersedeCurrentTicket)
        {
            m_currentTicket?.MarkSuperseded();
        }
        request(manager);
        m_explicitReloadPending = true;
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
        m_explicitReloadPending = false;
        if (m_manager is null)
        {
            ScriptDiagnosticPublisher.ClearAll();
            return;
        }

        if (m_liveProjection is { } projection)
        {
            projection.cancellation.Cancel();
            FinishLiveProjection(projection);
        }
        m_manager.Dispose();
        m_currentTicket?.MarkCanceled("Project scripting stopped before this request could activate.");
        m_manager = null;
        m_compilation = null;
        m_compilationTicket = null;
        m_pendingCompletion = null;
        m_hideCompilationOnNextUpdate = false;
        m_showCompilation = false;
        m_blockFollowingUpdates = false;
        m_activationFailure = null;
        ScriptDiagnosticPublisher.ClearAll();
    }

    private sealed class ExecutionRegistration(
        EditorScripting owner,
        ScriptExecutionSession session
    ) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (!ReferenceEquals(owner.m_execution, session))
            {
                return;
            }
            session.Discard();
            owner.m_execution = null;
            if (owner.m_refreshAuthoring)
            {
                owner.m_refreshAuthoring = false;
                owner.QueueReload(static manager => manager.RecompileScripting(), supersedeCurrentTicket: false);
            }
        }
    }

    private sealed record LiveProjection(
        ScriptCompilationTicket? ticket,
        ScriptCompilationResult result,
        CancellationTokenSource cancellation,
        Task work,
        Task retirement
    );

    private sealed record PendingCompletion(
        ScriptCompilationTicket? ticket,
        ScriptCompilationResult result,
        bool succeeded,
        string status
    );
}
