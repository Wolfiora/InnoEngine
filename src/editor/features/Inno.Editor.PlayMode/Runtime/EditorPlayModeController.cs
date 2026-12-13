using System;
using System.Collections.Generic;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scripting.Api;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.UI.Runtime;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Implements the deterministic state machine for one editor Play Mode workflow.
/// </summary>
/// <remarks>
/// The editor host advances transitions at frame-safe points. Editable scenes remain owned by the
/// scene workspace while the controller owns only the isolated runtime session.
/// </remarks>
public sealed class EditorPlayModeController :
    IEditorPlayMode,
    IEditorReloadGuard,
    IDisposable
{
    private readonly EventDispatcher m_stateDispatcher = new();
    private readonly EventHub m_stateEvents;
    private readonly IEditorHistoryIsolation m_history;
    private readonly IEditorAudioHost? m_audio;
    private readonly EngineHost m_engineHost;
    private readonly Logger m_log;
    private readonly RuntimeSessionOptions m_runtimeOptions;
    private readonly IEditorScenePlayMode m_scenes;
    private readonly IEditorScriptCompilation m_scripting;

    private IDisposable? m_historyIsolation;
    private IDisposable? m_sceneLease;
    private IDisposable? m_generationLease;
    private IDisposable? m_retirementReservation;
    private RetirementBarrier? m_retirement;
    private List<Exception>? m_retirementFailures;
    private bool m_entryFailed;
    private Exception? m_startupRetirementFailure;
    private IScriptCompilationTicket? m_compilationTicket;
    private RuntimeSession? m_runtimeSession;
    private RuntimeSession? m_presentation;
    private IDisposable? m_presentationSuspension;
    private (int width, int height)? m_outputSize;
    private ScriptExecutionSession? m_execution;
    private IDisposable? m_workerAudioLease;
    private IDisposable? m_liveCompilation;
    private EditorExecutionInputBridge? m_input;
    private InputSnapshot m_snapshot = InputSnapshot.empty;
    private EditorPlayModeState m_state;
    private float m_playTime;
    private long m_frameCount;
    private bool m_paused;
    private bool m_startClock;
    private int? m_randomSeed;
    private string? m_lastFailure;
    private LogSessionID m_activeSessionID;
    private bool m_disposed;

    /// <summary>
    /// Creates a Play Mode controller around the runtime host, scene snapshot, scripting, and history boundaries.
    /// </summary>
    /// <param name="engineHost">
    /// The application host that owns every isolated Play Mode runtime session.
    /// </param>
    /// <param name="runtimeOptions">
    /// The validated Play Mode storage and timing policy used for every accepted request.
    /// </param>
    /// <param name="scenes">
    /// The scene workspace that creates isolated runtime scene sessions.
    /// </param>
    /// <param name="scripting">
    /// The script compilation service that publishes generation readiness.
    /// </param>
    /// <param name="history">
    /// The editor history boundary isolated during simulation.
    /// </param>
    /// <param name="logs">
    /// The application log router that receives Play Mode lifecycle failures.
    /// </param>
    /// <param name="audio">
    /// Optional Editor audio host that creates an isolated backend generation for Play Mode.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when any dependency is <see langword="null"/>.
    /// </exception>
    public EditorPlayModeController(
        EngineHost engineHost,
        RuntimeSessionOptions runtimeOptions,
        IEditorScenePlayMode scenes,
        IEditorScriptCompilation scripting,
        IEditorHistoryIsolation history,
        LogRouter logs,
        IEditorAudioHost? audio = null
    ) {
        ArgumentNullException.ThrowIfNull(engineHost);
        ArgumentNullException.ThrowIfNull(runtimeOptions);
        ArgumentNullException.ThrowIfNull(scenes);
        ArgumentNullException.ThrowIfNull(scripting);
        ArgumentNullException.ThrowIfNull(history);
        m_engineHost = engineHost;
        m_runtimeOptions = runtimeOptions;
        if (runtimeOptions.kind != RuntimeSessionKind.Play)
        {
            throw new ArgumentException(
                "Editor Play Mode requires RuntimeSessionKind.Play options.",
                nameof(runtimeOptions)
            );
        }
        m_scenes = scenes;
        m_scripting = scripting;
        m_history = history;
        m_audio = audio;
        ArgumentNullException.ThrowIfNull(logs);
        m_log = logs.CreateLogger<EditorPlayModeController>();
        m_stateEvents = m_stateDispatcher.CreateHub();
    }

    /// <summary>
    /// Gets the current Play Mode transition state.
    /// </summary>
    public EditorPlayModeState state => m_state;

    /// <summary>
    /// Gets whether isolated runtime scenes are actively simulating.
    /// </summary>
    public bool isPlaying => m_state == EditorPlayModeState.Playing;

    /// <summary>
    /// Gets whether the playing session holds its frames until it is resumed or stepped.
    /// </summary>
    public bool isPaused => m_state == EditorPlayModeState.Playing && m_paused;

    /// <summary>
    /// Gets the number of frames simulated by the active Play session.
    /// </summary>
    public long frameCount => m_frameCount;

    /// <summary>
    /// Gets the active Play session, or <see langword="null"/> while no Play world is simulating.
    /// </summary>
    [ScriptingApiIgnore]
    public RuntimeSession? session => m_state == EditorPlayModeState.Playing ? m_runtimeSession : null;

    /// <summary>
    /// Gets the most recent transition or simulation failure.
    /// </summary>
    public string? lastFailure => m_lastFailure;

    /// <summary>
    /// Gets the isolated runtime log session associated with the current request.
    /// </summary>
    public LogSessionID activeSessionID => m_activeSessionID;

    /// <inheritdoc/>
    bool IEditorReloadGuard.canRequestReload => !m_disposed && (m_state == EditorPlayModeState.Editing || isLive);

    /// <inheritdoc/>
    bool IEditorReloadGuard.canActivateReload
        => !m_disposed
           && m_state is EditorPlayModeState.Editing or EditorPlayModeState.Compiling
           && m_runtimeSession is null && m_sceneLease is null && m_generationLease is null;

    /// <inheritdoc/>
    string? IEditorReloadGuard.blockingReason
        => m_state == EditorPlayModeState.Editing
           ? null
           : "Stop Play Mode and wait for its runtime session to retire before replacing the authoring generation.";

    /// <inheritdoc/>
    public IDisposable ListenStateChanges(Action<EditorPlayModeState> listener)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(listener);
        return m_stateEvents.Listen<StateTransitionEvent>(notification =>
        {
            try
            {
                listener(notification.state);
            }
            catch (Exception failure)
            {
                notification.failures.Add(failure);
            }
        });
    }

    /// <summary>
    /// Requests a fresh script generation before preparing an isolated runtime session with the configured seed policy.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the controller accepted a new request; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the controller has been disposed.
    /// </exception>
    public bool EnterPlayMode() => EnterPlayMode(null);

    /// <summary>
    /// Requests a fresh script generation before preparing an isolated runtime session.
    /// </summary>
    /// <param name="randomSeed">
    /// The seed of the Play session's random stream, or null to use the configured session seed policy.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the controller accepted a new request; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the controller has been disposed.
    /// </exception>
    public bool EnterPlayMode(int? randomSeed)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_state is not (EditorPlayModeState.Editing or EditorPlayModeState.Failed))
        {
            return false;
        }
        m_engineHost.generations.EnsureReady("enter Play Mode");
        m_entryFailed = false;
        m_randomSeed = randomSeed;
        m_retirement = null;
        m_lastFailure = null;
        m_activeSessionID = LogSessionID.none;
        m_compilationTicket = m_scripting.RequestCompilation();
        SetState(EditorPlayModeState.Compiling);
        return true;
    }

    /// <summary>
    /// Requests cancellation, runtime-session disposal, or dismissal of a failed transition.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the current state accepted the request; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the controller has been disposed.
    /// </exception>
    public bool ExitPlayMode()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        switch (m_state)
        {
            case EditorPlayModeState.Compiling:
                CompleteEditingTransition();
                return true;
            case EditorPlayModeState.Preparing:
            case EditorPlayModeState.Playing:
                SetState(EditorPlayModeState.Stopping);
                return true;
            case EditorPlayModeState.Failed:
                CompleteEditingTransition();
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Advances at most one Play Mode transition at an editor-controlled frame-safe point.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after the controller has been disposed.
    /// </exception>
    [ScriptingApiIgnore]
    public void AdvanceTransition()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        switch (m_state)
        {
            case EditorPlayModeState.Compiling:
                AdvanceCompilation();
                break;
            case EditorPlayModeState.Preparing:
                PrepareRuntimeSession();
                break;
            case EditorPlayModeState.Stopping:
                StopRuntimeSession();
                break;
        }
    }

    /// <summary>
    /// Pumps the isolated worker input and presentation, or advances the local runtime session.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed editor frame time in seconds.
    /// </param>
    [ScriptingApiIgnore]
    public void Tick(float deltaTime)
    {
        if (world is { } current && Recover(current))
        {
            return;
        }
        if (!m_paused)
        {
            Simulate(deltaTime);
        }
    }

    /// <summary>
    /// Holds the frames of the playing session until it is resumed or stepped.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a running session was paused.
    /// </returns>
    public bool Pause()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_state != EditorPlayModeState.Playing || m_paused)
        {
            return false;
        }
        if (world is { } current)
        {
            m_startClock = false;
            current.Pause();
            Synchronize(current);
        }
        m_paused = true;
        return true;
    }

    /// <summary>
    /// Resumes frame simulation of a paused session.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when a paused session was resumed.
    /// </returns>
    public bool Resume()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (!isPaused)
        {
            return false;
        }
        world?.Resume();
        m_paused = false;
        return true;
    }

    /// <summary>
    /// Simulates frames of a paused session with the session's fixed delta time.
    /// </summary>
    /// <param name="frames">
    /// The positive number of frames to simulate.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the session remained playing after every requested frame.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="frames"/> is not positive.
    /// </exception>
    public bool Step(int frames)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        if (!isPaused)
        {
            return false;
        }
        if (world is not null)
        {
            long expected = checked(m_frameCount + frames);
            Simulate(m_runtimeOptions.fixedDeltaTime, frames);
            return isPlaying && m_frameCount == expected;
        }
        for (int frame = 0; frame < frames && m_state == EditorPlayModeState.Playing; frame++)
        {
            Simulate(m_runtimeOptions.fixedDeltaTime);
        }
        return m_state == EditorPlayModeState.Playing;
    }

    /// <summary>
    /// Releases the isolated runtime session and history scope owned by this controller.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        if (m_startupRetirementFailure is not null)
        {
            throw m_startupRetirementFailure;
        }
        try
        {
            if (m_runtimeSession is not null || m_execution is not null)
            {
                SetState(EditorPlayModeState.Stopping);
            }
            ReleasePlayResources();
            if (m_state != EditorPlayModeState.Editing)
            {
                CompleteEditingTransition();
            }
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception failure)
        {
            m_engineHost.generations.Fault(failure);
            throw;
        }
        m_stateEvents.Dispose();
        m_disposed = true;
    }

    internal EditorPlayExecutionOptions? execution { get; init; }

    internal ScriptExecutionSession? world => isLive ? m_execution : null;

    internal InputSnapshot inputSnapshot
        => m_state == EditorPlayModeState.Playing && m_runtimeSession is not null
           ? m_runtimeSession.subsystems.GetRequiredSubsystem<InputRuntime>().snapshot
           : m_snapshot;

    internal void RequestGameOutput(
        int width,
        int height
    ) => m_outputSize = world is not null && width > 0 && height > 0 ? (width, height) : null;

    internal void Quiesce()
    {
        if (m_disposed)
        {
            return;
        }
        SetState(EditorPlayModeState.Stopping);
        List<Exception>? failures = null;
        try
        {
            new RetirementBarrier("Play Mode before generation activation").Wait(ReleasePlayResources);
        }
        catch (Exception exception)
        {
            m_engineHost.generations.Fault(exception);
            if (RetirementPendingException.Find(exception) is not null)
            {
                throw;
            }
            failures = [exception];
            m_lastFailure = $"Play Mode could not release its runtime generation: {exception.Message}";
        }
        try
        {
            CompleteEditingTransition();
        }
        catch (Exception exception)
        {
            failures ??= [];
            failures.Add(exception);
        }

        if (failures is not null)
        {
            throw new InvalidOperationException(
                "Assembly reload cannot continue because Play Mode still owns generation-bound runtime state.",
                new AggregateException(failures)
            );
        }
    }

    internal IDisposable? EnterPresentationScope()
    {
        if (m_state != EditorPlayModeState.Playing || m_runtimeSession is not RuntimeSession session)
        {
            return null;
        }
        IDisposable? sessionScope = null;
        IDisposable? audioScope = null;
        IDisposable? uiScope = null;
        try
        {
            sessionScope = session.EnterExecutionScope();
            audioScope = m_audio?.EnterExecutionScope(session);
            uiScope = session.subsystems.GetRequiredSubsystem<UIRuntime>().EnterExecutionScope();
            return new PresentationScope(sessionScope, audioScope, uiScope);
        }
        catch
        {
            uiScope?.Dispose();
            audioScope?.Dispose();
            sessionScope?.Dispose();
            throw;
        }
    }

    private bool isLive => isPlaying && m_execution is not null;

    private bool Recover(ScriptExecutionSession current)
    {
        try
        {
            if (!current.RecoverIfFailed())
            {
                return false;
            }
            m_paused = true;
            m_startClock = false;
            Synchronize(current);
            m_lastFailure = $"Execution restarted paused at committed frame {m_frameCount}.";
            m_log.Write(LogLevel.Warn, m_lastFailure);
        }
        catch (Exception failure)
        {
            m_lastFailure = $"Play Mode recovery failed: {failure.Message}";
            m_log.Write(LogLevel.Error, "Play Mode recovery failed: {0}", [failure]);
            SetState(EditorPlayModeState.Stopping);
        }
        return true;
    }

    private void Synchronize(ScriptExecutionSession current)
    {
        m_playTime += (current.acknowledgedFrame - m_frameCount) * m_runtimeOptions.fixedDeltaTime;
        m_frameCount = current.acknowledgedFrame;
        m_input!.Apply(current.textInput, current.active!.Value.generation);
        if (current.CaptureChangedScenes() is { } snapshot)
        {
            m_scenes.RefreshPlayMode(snapshot.capturedState!.sceneIDs, snapshot.activeSceneID, snapshot.scenes);
        }
    }

    private void Simulate(
        float deltaTime,
        int frames = 0
    ) {
        if (!isPlaying)
        {
            return;
        }
        try
        {
            if (m_execution is { } current)
            {
                if (m_startClock)
                {
                    m_startClock = false;
                    current.Resume();
                }
                if (frames == 0 && !current.Poll())
                {
                    return;
                }
                m_snapshot = m_input!.Capture(current.acknowledgedFrame, deltaTime);
                ReadOnlyMemory<byte> sample = execution!.encodeInput(m_snapshot);
                if (frames > 0)
                {
                    current.Step(frames, sample, m_outputSize);
                }
                Synchronize(current);
                if (frames == 0)
                {
                    current.Sample(sample, m_outputSize);
                }
                return;
            }
            else
            {
                RuntimeSession session = m_runtimeSession ?? throw new InvalidOperationException("Play has no active runtime session.");
                using var ui = new RuntimeUIScope(session);
                session.Tick(deltaTime);
            }
            m_playTime += Math.Max(0f, deltaTime);
            m_frameCount++;
        }
        catch (Exception exception)
        {
            if (world is { } failed && Recover(failed))
            {
                return;
            }
            m_lastFailure = $"Play Mode frame update failed: {exception.Message}";
            m_log.Write(LogLevel.Error, "Play Mode frame update failed: {0}", [exception]);
            SetState(EditorPlayModeState.Stopping);
        }
    }

    private void AdvanceCompilation()
    {
        IScriptCompilationTicket? ticket = m_compilationTicket;
        if (ticket is null)
        {
            Fail("Play Mode lost its script compilation ticket.");
            return;
        }
        switch (ticket.state)
        {
            case ScriptCompilationTicketState.Queued:
            case ScriptCompilationTicketState.Compiling:
                return;
            case ScriptCompilationTicketState.Succeeded:
                SetState(EditorPlayModeState.Preparing);
                return;
            case ScriptCompilationTicketState.Failed:
                Fail(CreateCompilationFailure(ticket));
                return;
            case ScriptCompilationTicketState.Canceled:
            case ScriptCompilationTicketState.Superseded:
                Fail(
                    $"Play Mode did not start because its script request was {ticket.state.ToString().ToLowerInvariant()}. {ticket.status}"
                );
                return;
            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private void PrepareRuntimeSession()
    {
        try
        {
            m_historyIsolation ??= m_history.BeginHistoryIsolation();
            if (execution is not null)
            {
                if (m_execution is null)
                {
                    if (m_audio is not null && !m_audio.TryQuiesceAudition())
                    {
                        return;
                    }
                    m_workerAudioLease ??= m_audio?.SuspendForPlayWorker();
                    ScriptCompilationResult result = m_compilationTicket?.result
                                                     ?? throw new InvalidOperationException("Play requires a completed compilation.");
                    m_execution = execution.createSession();
                    m_execution.PrepareInitial(result, m_scenes.CaptureStartSceneSet, m_randomSeed ?? m_runtimeOptions.randomSeed);
                }
                if (!m_execution.TryPublish())
                {
                    return;
                }
                m_presentation = m_engineHost.CreateSession(new RuntimeSessionOptions
                {
                    kind = RuntimeSessionKind.Play,
                    applicationID = m_runtimeOptions.applicationID,
                    jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                    discoverSubsystems = false,
                    assetLookup = m_runtimeOptions.assetLookup,
                    referenceResolvers = m_runtimeOptions.referenceResolvers,
                    createSubsystems = _ =>
                    [
                        RuntimeSubsystemBinding.For(owner => new InputRuntime(execution.createInput(), owner.identities, owner.events))
                    ]
                });
                m_presentationSuspension = m_presentation.scenes.SuspendLifecycle();
                m_sceneLease = m_scenes.BeginPlayMode(m_presentation, m_execution.InspectObject);
                m_input = new EditorExecutionInputBridge(m_presentation.subsystems.GetRequiredSubsystem<InputRuntime>());
                m_liveCompilation = ((IEditorLiveCompilation)m_scripting).BindExecution(m_execution);
                m_activeSessionID = LogSessionID.Create();
                m_startClock = true;
            }
            else
            {
                m_runtimeSession = m_engineHost.CreateSession(
                    m_randomSeed is null ? m_runtimeOptions : m_runtimeOptions with { randomSeed = m_randomSeed }
                );
                m_generationLease = m_engineHost.generations.AcquireRead("active Play Mode session");
                using (m_runtimeSession.EnterExecutionScope())
                using (var ui = new RuntimeUIScope(m_runtimeSession))
                {
                    m_sceneLease = m_scenes.BeginPlayMode(m_runtimeSession);
                }
                m_activeSessionID = m_runtimeSession.sessionID;
            }
            m_playTime = 0f;
            m_frameCount = 0;
            m_paused = false;
            SetState(EditorPlayModeState.Playing);
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Play Mode entry failed: {0}", [exception]);
            m_lastFailure = $"Play Mode could not start: {exception.Message}";
            m_entryFailed = true;
            SetState(EditorPlayModeState.Stopping);
            if (RetirementPendingException.Find(exception) is RetirementTimeoutException)
            {
                m_startupRetirementFailure = exception;
                throw;
            }
            StopRuntimeSession();
        }
    }

    private void StopRuntimeSession()
    {
        try
        {
            ReleasePlayResources();
            if (m_entryFailed)
            {
                SetState(EditorPlayModeState.Failed);
            }
            else
            {
                CompleteEditingTransition();
            }
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is RetirementTimeoutException)
        {
            m_engineHost.generations.Fault(failure);
            m_lastFailure = failure.Message;
            throw;
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null) { }
        catch (Exception exception)
        {
            m_engineHost.generations.Fault(exception);
            m_lastFailure = $"Edit Mode could not be restored: {exception.Message}";
            m_log.Write(LogLevel.Error, "Play Mode retirement failed; the host must restart: {0}", [exception]);
            SetState(EditorPlayModeState.Failed);
        }
    }

    private void ReleasePlayResources()
    {
        if (m_startupRetirementFailure is not null)
        {
            throw m_startupRetirementFailure;
        }
        // The owner thread hands admission to the retirement reservation before it can process another frame.
        m_generationLease?.Dispose();
        m_generationLease = null;
        if (m_sceneLease is null && m_runtimeSession is null && m_execution is null
            && m_workerAudioLease is null && m_historyIsolation is null
        ) {
            return;
        }
        if (m_retirementReservation is null && m_engineHost.generations.state == GenerationState.Ready)
        {
            if (!m_engineHost.generations.TryAcquireChange("retire Play Mode", out m_retirementReservation))
            {
                throw new RetirementPendingException("Play Mode retirement is waiting for the active generation reader.");
            }
        }
        m_retirement ??= new RetirementBarrier("Editor Play Mode");
        if (!m_retirement.TryComplete(ReleasePlayResourcesCore))
        {
            throw new RetirementPendingException("Play Mode is still draining its runtime session.");
        }
        m_retirementReservation?.Dispose();
        m_retirementReservation = null;
    }

    private void ReleasePlayResourcesCore()
    {
        if (m_execution is not null)
        {
            DisposeResource(ref m_liveCompilation, ref m_retirementFailures);
            execution!.releaseOutput();
            DisposeResource(ref m_input, ref m_retirementFailures);
            m_outputSize = null;
            m_snapshot = InputSnapshot.empty;
        }
        DisposeResource(ref m_sceneLease, ref m_retirementFailures);
        DisposeResource(ref m_presentation, ref m_retirementFailures);
        DisposeResource(ref m_presentationSuspension, ref m_retirementFailures);
        DisposeResource(ref m_execution, ref m_retirementFailures);
        DisposeResource(ref m_workerAudioLease, ref m_retirementFailures);
        DisposeResource(ref m_runtimeSession, ref m_retirementFailures);
        DisposeResource(ref m_historyIsolation, ref m_retirementFailures);
        if (m_retirementFailures is not null)
        {
            var failure = new AggregateException("Play Mode resource disposal failed.", m_retirementFailures);
            m_retirementFailures = null;
            throw failure;
        }
    }

    private void Fail(string failure)
    {
        m_lastFailure = failure;
        ReleasePlayResources();
        SetState(EditorPlayModeState.Failed);
    }

    private void CompleteEditingTransition()
    {
        m_compilationTicket = null;
        m_activeSessionID = LogSessionID.none;
        m_playTime = 0f;
        SetState(EditorPlayModeState.Editing);
    }

    private void SetState(EditorPlayModeState value)
    {
        if (m_state == value)
        {
            return;
        }
        m_state = value;
        var notification = new StateTransitionEvent(value);
        m_stateDispatcher.Emit(notification);
        if (notification.failures.Count != 0)
        {
            throw new AggregateException("One or more Play Mode state observers failed.", notification.failures);
        }
    }

    private static string CreateCompilationFailure(IScriptCompilationTicket ticket)
    {
        ScriptCompilationResult? compilation = ticket.result;
        if (compilation is null)
        {
            return $"Play Mode requires a valid script generation. {ticket.status}";
        }
        for (int i = 0; i < compilation.diagnostics.Count; i++)
        {
            ScriptDiagnostic diagnostic = compilation.diagnostics[i];
            if (diagnostic.severity == DiagnosticSeverity.Error)
            {
                return $"Play Mode is unavailable because scripts did not compile: {diagnostic.message}";
            }
        }
        return "Play Mode is unavailable because the active script compilation failed.";
    }

    private static void DisposeResource<T>(
        ref T? resource,
        ref List<Exception>? failures
    ) where T : class, IDisposable
    {
        T? owned = resource;
        if (owned is null)
        {
            return;
        }
        try
        {
            owned.Dispose();
        }
        catch (Exception pendingRetirement) when (RetirementPendingException.Find(pendingRetirement) is not null)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures ??= [];
            failures.Add(exception);
        }
        resource = null;
    }

    private sealed class StateTransitionEvent(EditorPlayModeState state) : Event
    {
        internal EditorPlayModeState state { get; } = state;
        internal List<Exception> failures { get; } = [];
    }

    private sealed class PresentationScope(
        IDisposable sessionScope,
        IDisposable? audioScope,
        IDisposable uiScope
    ) : IDisposable
    {
        private IDisposable? m_sessionScope = sessionScope;
        private IDisposable? m_audioScope = audioScope;
        private IDisposable? m_uiScope = uiScope;

        /// <summary>
        /// Releases the UI, audio, and session execution scopes in reverse acquisition order.
        /// </summary>
        public void Dispose()
        {
            IDisposable? session = m_sessionScope;
            IDisposable? audio = m_audioScope;
            IDisposable? ui = m_uiScope;
            m_sessionScope = null;
            m_audioScope = null;
            m_uiScope = null;
            try
            {
                ui?.Dispose();
            }
            finally
            {
                try
                {
                    audio?.Dispose();
                }
                finally
                {
                    session?.Dispose();
                }
            }
        }
    }
}
