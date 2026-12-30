using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Owns one project world's published generation and at most one compilation being prepared.
/// All operations start on the Editor owner thread between simulation frames.
/// </summary>
public sealed class ScriptExecutionSession : IDisposable
{
    private const int REFRESH_LIMIT = 3;
    private const int PREPARATION_SECONDS = 30;

    private readonly IScriptExecutionProject m_project;
    private readonly ScriptExecutionSupervisor m_supervisor;
    private readonly Guid m_sessionID = Guid.NewGuid();
    private long m_generation;
    private long m_continuityStart;
    private string? m_revision;
    private ScriptCompilationResult? m_pendingCompilation;
    private Task<bool>? m_preparation;
    private Task<bool>? m_discard;
    private ScriptExecutionPublicationResult? m_rejection;
    private Task<bool>? m_sessionExit;
    private CancellationTokenSource? m_cancellation;
    private ScriptExecutionIdentity? m_active;
    private PropertyEdit? m_propertyEdit;
    private bool m_checkpointDirty;
    private bool m_disposed;
    private bool m_running;
    private Task<ScriptExecutionReceipt>? m_sample;
    private bool m_presenting;
    private (byte[] payload, CancellationToken lifetime)? m_preview;
    private (ScriptExecutionIdentity identity, long frame, ulong editVersion, ScriptExecutionViewports viewports)? m_pausedPresentation;
    private int m_refreshes;
    private bool m_frozen;
    private bool m_controlled;
    private ScriptExecutionSceneSet? m_pendingSnapshot;
    private ScriptExecutionHierarchy? m_pendingHierarchy;
    private ScriptExecutionSceneSet? m_committed;
    private ScriptExecutionArtifacts? m_deployment;
    private Task<ScriptExecutionSceneSet?>? m_backgroundCapture;
    private bool m_initialCapture;
    private (Task<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> completion, bool mutation, bool properties)? m_sceneEdit;
    private Task<ScriptExecutionHierarchy?>? m_hierarchyRead;
    private Task? m_sceneRead;
    private ScriptExecutionHierarchy? m_hierarchy;
    private bool m_hierarchyDirty = true;
    private bool m_sceneAdmissionClosed;
    private long m_lastCaptureFrame;

    /// <summary>
    /// Borrows the project and its worker supervisor until this world retires.
    /// </summary>
    /// <param name="project">
    /// The opened project supplying immutable runtime content.
    /// </param>
    /// <param name="supervisor">
    /// The installed Editor's process owner.
    /// </param>
    public ScriptExecutionSession(
        IScriptExecutionProject project,
        ScriptExecutionSupervisor supervisor
    ) {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(supervisor);
        m_project = project;
        m_supervisor = supervisor;
    }

    /// <summary>
    /// Gets the last completed worker frame observed by this owner, including inherited frames.
    /// </summary>
    public long acknowledgedFrame { get; private set; }

    /// <summary>
    /// Gets the revision of scene edits observed outside advancing simulation frames.
    /// </summary>
    public ulong sceneEditVersion { get; private set; }

    /// <summary>
    /// Gets the ready dimensions of this generation's interactive surface.
    /// </summary>
    public ScriptExecutionViewports presentedViewports { get; private set; }

    /// <summary>
    /// Gets the most recent frame's text control request, scoped to this world.
    /// </summary>
    public ScriptExecutionTextInput? textInput { get; private set; }

    /// <summary>
    /// Gets the last failed exchange or process exit that required recovery.
    /// </summary>
    public string? recoveryReason { get; private set; }

    /// <summary>
    /// Gets the current generation's nonfatal hierarchy and checkpoint rejections.
    /// Each warning clears when its next exchange succeeds.
    /// </summary>
    public (string? hierarchy, string? checkpoint) snapshotWarnings
        => m_active is { } identity ? m_supervisor.GetSnapshotWarnings(identity) : default;

    /// <summary>
    /// Gets the published identity, or null before initial publication and after retirement.
    /// </summary>
    public ScriptExecutionIdentity? active => m_active;

    /// <summary>
    /// Gets the last immutable hierarchy received for the active worker generation without waiting for IPC.
    /// A checkpoint handoff publishes with its baseline. Initial and recovered worlds obtain their baseline after publication.
    /// </summary>
    public ScriptExecutionHierarchy? hierarchy => m_hierarchy?.identity == m_active ? m_hierarchy : null;

    /// <summary>
    /// Gets whether the current worker accepts a new scene mutation at its paused safe point.
    /// </summary>
    public bool canSubmitSceneEdit => !m_running && canSubmitPropertyEdit;

    /// <summary>
    /// Gets whether simulation is advancing between control requests.
    /// </summary>
    public bool isRunning => m_running;

    /// <summary>
    /// Gets whether a running property edit is awaiting confirmation or rollback.
    /// </summary>
    public bool isEditingProperties => m_propertyEdit is not null;

    /// <summary>
    /// Gets whether an authorized property transaction can queue at a simulation boundary.
    /// </summary>
    public bool canSubmitPropertyEdit
        => hierarchy is not null
           && (m_running ? !isPreparing : m_hierarchyRead is null && !m_hierarchyDirty)
           && !m_sceneAdmissionClosed
           && m_sceneEdit is null
           && (m_running || m_presenting || m_sample is not { IsCompleted: false });

    /// <summary>
    /// Gets whether the owner must revisit a staged compilation at a frame boundary.
    /// </summary>
    public bool isPreparing => m_preparation is not null;

    /// <summary>
    /// Gets the previous worker's exit and artifact release after the most recent publication.
    /// Observe failures before completing the reload request. The published world may advance while retirement runs.
    /// </summary>
    public Task retirement { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Checks whether the active scene checkpoint descends from the given published generation through live handoffs.
    /// </summary>
    /// <param name="sessionID">
    /// The session that issued the original receipt.
    /// </param>
    /// <param name="generation">
    /// The original published generation.
    /// </param>
    /// <returns>
    /// Whether the generation lies in the active checkpoint chain. Recovery starts a new chain.
    /// </returns>
    public bool PreservesCheckpoint(
        Guid sessionID,
        long generation
    ) => m_active is { } identity && identity.sessionID == sessionID
         && generation >= m_continuityStart && generation <= identity.generation;

    /// <summary>
    /// Waits for worker preparation when the caller must enter a synchronous Play test scope.
    /// Ordinary actions poll <see cref="AdvancePublication"/> at the frame boundary instead.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels this wait. Other pending previews may still need the same preparation.
    /// </param>
    public void WaitForPreparation(CancellationToken cancellationToken)
        => m_preparation?.WaitAsync(cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Requests an image of an immutable document without advancing this session or its previews.
    /// </summary>
    /// <param name="document">
    /// The snapshot to render. Its bytes must remain unchanged until completion.
    /// </param>
    /// <returns>
    /// Detached view metadata and an optional rendered image.
    /// </returns>
    public ValueTask<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)> RenderDocumentAsync(
        ScriptExecutionDocument document
    ) {
        ArgumentNullException.ThrowIfNull(document);
        return m_supervisor.RenderDocumentAsync(RequireActive(), document);
    }

    /// <summary>
    /// Starts a separate simulation of one detached scene inside the published worker.
    /// </summary>
    /// <param name="start">
    /// One authored scene with an optional seed and initializer. The payload is borrowed until this call returns.
    /// </param>
    /// <returns>
    /// An owner-thread preview. Dispose it when the requesting client closes or the generation changes.
    /// </returns>
    public ScriptExecutionPreview OpenPreview(ScriptExecutionPreviewStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        return new ScriptExecutionPreview(m_supervisor, RequireActive(), start);
    }

    /// <summary>
    /// Captures the bounded start scenes on the authoring thread before starting a worker.
    /// </summary>
    /// <param name="compilation">
    /// The exact compilation accepted by the Play request.
    /// </param>
    /// <param name="capture">
    /// Reads the active identity and scene payloads within the supplied count and byte limits.
    /// </param>
    /// <param name="randomSeed">
    /// The requested deterministic seed, or null to choose one in the worker.
    /// </param>
    public void PrepareInitial(
        ScriptCompilationResult compilation,
        Func<int, int, CancellationToken, (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads)> capture,
        int? randomSeed
    ) {
        ArgumentNullException.ThrowIfNull(capture);
        (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> scenes) = capture(
            ScriptExecutionSceneSet.SCENE_LIMIT,
            ScriptExecutionSceneSet.SCENE_BYTES_LIMIT,
            CancellationToken.None
        );
        Prepare(compilation, new ScriptExecutionSceneSet(activeSceneID, scenes) { randomSeed = randomSeed });
    }

    /// <summary>
    /// Begins preparing a compiled generation. Identical active script inputs reuse the published world.
    /// </summary>
    /// <param name="compilation">
    /// The successful immutable compiler result.
    /// </param>
    /// <param name="initialScenes">
    /// The starting scene set for the first generation only.
    /// </param>
    public void Prepare(
        ScriptCompilationResult compilation,
        ScriptExecutionSceneSet? initialScenes = null
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(compilation);
        if (!compilation.success || compilation.outputDirectory is null)
        {
            throw new InvalidOperationException("A world requires a published compilation.");
        }
        if (isPreparing || isEditingProperties || (m_active is null) != (initialScenes is not null))
        {
            throw new InvalidOperationException("The compilation does not match the current world transition.");
        }
        if (m_revision == compilation.outputDirectory && m_active is { } current && m_supervisor.HasAuthority(current))
        {
            return;
        }

        ScriptExecutionIdentity? source = m_active;
        m_pendingCompilation = compilation;
        m_generation = checked(m_generation + 1);
        ScriptExecutionIdentity candidate = next;
        m_cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(PREPARATION_SECONDS));
        try
        {
            m_preparation = m_project.UseRuntimeContentPackAsync(PrepareWorkerAsync, m_cancellation.Token);
        }
        catch
        {
            ClearPreparation();
            throw;
        }

        async Task<bool> PrepareWorkerAsync(
            string pack,
            CancellationToken cancellationToken
        ) {
            if (source is null)
            {
                m_pendingSnapshot = initialScenes;
                return await m_supervisor.StageCompilationAsync(
                    candidate,
                    m_project.projectDirectory,
                    compilation,
                    initialScenes!,
                    pack,
                    cancellationToken
                ).ConfigureAwait(false);
            }

            ScriptExecutionCheckpoint checkpoint = await CaptureAsync(source.Value).ConfigureAwait(false);
            m_pendingSnapshot = checkpoint.sceneSet;
            return await CompleteHandoffAsync(
                candidate,
                m_supervisor.StageCompilationHandoffAsync(
                    candidate,
                    m_project.projectDirectory,
                    compilation,
                    checkpoint,
                    pack,
                    cancellationToken
                ),
                cancellationToken
            ).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Publishes a ready candidate at the current state, refreshing it if simulation or scene edits
    /// changed that state during preparation.
    /// </summary>
    /// <returns>
    /// The exact pending, published or displaced generation, or a failure after candidate retirement.
    /// </returns>
    public ScriptExecutionPublicationResult AdvancePublication()
    {
        if (m_disposed || m_sessionExit is not null)
        {
            return new(ScriptExecutionPublication.Superseded, m_active, ScriptExecutionFailure.Retired);
        }
        if (m_preparation is null)
        {
            if (m_active is { } current) return m_supervisor.CheckAuthority(current);
            return new(ScriptExecutionPublication.Failed, null, ScriptExecutionFailure.NoActiveGeneration);
        }
        var pending = new ScriptExecutionPublicationResult(ScriptExecutionPublication.Preparing, next);
        if (m_rejection is { } rejected)
        {
            return Discard(wait: false) ? rejected : pending;
        }
        if (m_discard is not null)
        {
            return new(ScriptExecutionPublication.Superseded, next, ScriptExecutionFailure.Retired);
        }
        if (!m_preparation.IsCompleted) return pending;
        ScriptExecutionFailure reason = ScriptExecutionFailure.PreparationFailed;
        try
        {
            if (!m_preparation.GetAwaiter().GetResult())
            {
                throw new InvalidOperationException("The project worker slot was unavailable.");
            }
            m_cancellation!.Token.ThrowIfCancellationRequested();
            reason = ScriptExecutionFailure.PublicationFailed;
            m_sceneAdmissionClosed = true;
            if (HasPendingSceneExchange())
            {
                return pending;
            }
            ObserveSceneEdit();
            ObserveHierarchy();
            if (m_running && !m_frozen)
            {
                m_frozen = true;
                ScriptExecutionIdentity source = RequireActive();
                m_sample = ChangeClockAsync(source, ScriptExecutionOperation.Pause, m_sample);
                m_refreshes++;
                m_preparation = RefreshAsync(source, next, m_sample, m_cancellation.Token);
                return pending;
            }
            if (m_sample is { IsCompleted: false } || m_backgroundCapture is { IsCompleted: false })
            {
                return pending;
            }
            CompleteCapture();
            CompleteSample();
            if (!m_supervisor.TryPublishWithRetirement(next, m_active, out Task previousExit, out bool requiresRefresh))
            {
                if (!requiresRefresh)
                {
                    throw new InvalidOperationException("The prepared generation lost its publication boundary.");
                }
                if (++m_refreshes > REFRESH_LIMIT)
                {
                    throw new InvalidOperationException("The active world exceeded the checkpoint catch-up budget.");
                }
                m_preparation = RefreshAsync(RequireActive(), next, null, m_cancellation.Token);
                return pending;
            }
            if (m_pendingHierarchy is null)
            {
                m_continuityStart = next.generation;
            }
            m_active = next;
            ResetHierarchy(m_pendingHierarchy);
            ScriptExecutionArtifacts? previous = m_deployment;
            m_deployment = m_supervisor.RetainDeployment(next);
            m_committed = m_pendingSnapshot;
            m_initialCapture = true;
            if (m_committed?.capturedState is { } inherited)
            {
                acknowledgedFrame = inherited.frameCount;
                m_lastCaptureFrame = inherited.frameCount;
            }
            m_checkpointDirty = m_committed is null;
            previous?.Dispose();
            presentedViewports = default;
            textInput = null;
            retirement = previousExit;
            m_revision = m_pendingCompilation!.outputDirectory;
            ClearPreparation();
            if (m_running)
            {
                // The worker has already acknowledged its first surface. Poll observes the clock receipt.
                StartClock();
            }
            return new(ScriptExecutionPublication.Published, m_active);
        }
        catch (Exception failure)
        {
            if (failure is TimeoutException || m_cancellation?.IsCancellationRequested == true)
            {
                reason = ScriptExecutionFailure.DeadlineExceeded;
            }
            var result = new ScriptExecutionPublicationResult(ScriptExecutionPublication.Failed, next, reason, failure.Message)
            {
                failure = failure
            };
            if (m_preparation is null) return result;
            m_rejection = result;
            return Discard(wait: false) ? result : pending;
        }
    }

    /// <summary>
    /// Requests autonomous Play after publication. The next poll observes the worker acknowledgement.
    /// </summary>
    public void Resume()
    {
        DrainSceneExchanges();
        CompleteSample();
        m_controlled = true;
        if (!m_frozen)
        {
            StartClock();
        }
        ClearPreview();
        m_running = true;
    }

    /// <summary>
    /// Keeps the last confirmed recovery point while a sequence of running writes is in progress.
    /// </summary>
    /// <returns>
    /// An owner-thread scope. Release after the final write or rollback has been acknowledged.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The world cannot start a running property edit at this boundary.
    /// </exception>
    public IDisposable BeginPropertyEdit()
    {
        if (!m_running || isEditingProperties || !canSubmitPropertyEdit)
        {
            throw new InvalidOperationException("The world cannot start a property edit.");
        }
        m_propertyEdit = new PropertyEdit(this);
        return m_propertyEdit;
    }

    /// <summary>
    /// Drains accepted input and waits for the worker to stop between frames.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A running property edit has not finished.
    /// </exception>
    public void Pause()
    {
        if (isEditingProperties)
        {
            throw new InvalidOperationException("Finish the running property edit before pausing.");
        }
        DrainSceneExchanges();
        CompleteCapture();
        CompleteSample();
        Accept(m_supervisor.ControlAsync(RequireActive(), ScriptExecutionOperation.Pause).GetAwaiter().GetResult());
        m_running = false;
        m_pausedPresentation = null;
        CommitSnapshot();
    }

    /// <summary>
    /// Observes the previous receipt without waiting and reserves capacity for another input sample.
    /// </summary>
    /// <returns>
    /// True when the running worker can accept a new sample without dropping the previous one.
    /// </returns>
    public bool Poll()
    {
        if (m_sample is { IsCompleted: false } || HasPendingSceneExchange())
        {
            return false;
        }
        if (m_backgroundCapture is { IsCompleted: true })
        {
            CompleteCapture();
        }
        CompleteSample();
        return m_running && !m_sceneAdmissionClosed;
    }

    /// <summary>
    /// Submits detached viewport input without waiting for a frame. Call after a successful poll.
    /// </summary>
    /// <param name="input">
    /// The bounded input snapshot for one worker frame.
    /// </param>
    /// <param name="viewports">
    /// Extents of the visible viewports.
    /// </param>
    /// <param name="sceneNavigation">
    /// Scene camera gesture to consume once with this sample.
    /// </param>
    public void Sample(
        ReadOnlyMemory<byte> input,
        ScriptExecutionViewports viewports,
        ScriptExecutionSceneNavigation sceneNavigation = default
    ) {
        if (!m_running || m_frozen || m_sample is not null || HasPendingSceneExchange())
        {
            throw new InvalidOperationException("Play is paused or a sample is still outstanding.");
        }
        ScriptExecutionIdentity identity = RequireActive();
        bool capture = !isPreparing && !isEditingProperties && m_backgroundCapture is null
                       && acknowledgedFrame - m_lastCaptureFrame >= 120;
        m_sample = m_supervisor.ControlAsync(
            identity,
            capture ? ScriptExecutionOperation.SampleAndCapture : ScriptExecutionOperation.Sample,
            input: input,
            viewports: viewports,
            sceneNavigation: sceneNavigation
        );
        if (capture)
        {
            m_lastCaptureFrame = acknowledgedFrame;
            m_backgroundCapture = m_supervisor.ReceiveRecoveryAsync(identity, m_sample);
        }
    }

    /// <summary>
    /// Replaces the pending property preview for the paused worker. Only the latest sample reaches the next presentation.
    /// </summary>
    /// <param name="identity">
    /// The generation that owns the projected targets.
    /// </param>
    /// <param name="request">
    /// Bounded property replacements with their observed values.
    /// </param>
    /// <param name="cancellationToken">
    /// The editing operation's lifetime. Cancellation restores normal presentation.
    /// </param>
    /// <returns>
    /// Whether the active generation accepted the sample for presentation.
    /// </returns>
    public bool TryPreviewProperties(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneEdit request,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(request);
        if (m_active != identity || !canSubmitSceneEdit || cancellationToken.IsCancellationRequested || !cancellationToken.CanBeCanceled
            || request.operation != ScriptExecutionSceneEditOperation.SetProperties || !request.revisions.IsEmpty
        ) {
            return false;
        }
        byte[] payload = request.Encode();
        if (payload.Length > ScriptExecutionFrame.INPUT_BYTES_LIMIT)
        {
            return false;
        }
        m_preview = (payload, cancellationToken);
        m_pausedPresentation = null;
        return true;
    }

    /// <summary>
    /// Polls the paused presentation and submits a render only when its inputs change.
    /// </summary>
    /// <param name="viewports">
    /// The visible output extents; hidden viewports are absent.
    /// </param>
    /// <param name="sceneNavigation">
    /// Scene camera gesture to consume without advancing simulation.
    /// </param>
    /// <returns>
    /// Whether the presentation was submitted.
    /// </returns>
    public bool PresentPaused(
        ScriptExecutionViewports viewports,
        ScriptExecutionSceneNavigation sceneNavigation = default
    ) {
        if (m_running || m_frozen || m_sceneAdmissionClosed || m_active is not { } identity
            || HasPendingSceneMutationOrHierarchy() || m_sample is { IsCompleted: false } || m_backgroundCapture is { IsCompleted: false }
        ) {
            return false;
        }
        CompleteSample();
        (
            ScriptExecutionIdentity identity,
            long acknowledgedFrame,
            ulong sceneEditVersion,
            ScriptExecutionViewports viewports
        ) state = (
            identity,
            acknowledgedFrame,
            sceneEditVersion,
            viewports
        );
        if (m_preview is { lifetime.IsCancellationRequested: true })
        {
            ClearPreview();
        }
        if (m_pausedPresentation == state && sceneNavigation == default)
        {
            return false;
        }
        if (viewports == default && presentedViewports == default && m_pausedPresentation is null)
        {
            return false;
        }
        m_pausedPresentation = state;
        m_presenting = true;
        m_sample = m_supervisor.ControlAsync(
            identity,
            m_preview is null ? ScriptExecutionOperation.Present : ScriptExecutionOperation.PreviewProperties,
            input: m_preview?.payload ?? Array.Empty<byte>(),
            viewports: viewports,
            sceneNavigation: sceneNavigation
        );
        return true;
    }

    /// <summary>
    /// Advances an exact number of fixed frames at a paused barrier and waits for acknowledgement.
    /// </summary>
    /// <param name="frames">
    /// Positive frame count within the automation budget.
    /// </param>
    /// <param name="input">
    /// Detached input for the first frame. Subsequent frames retain held controls.
    /// </param>
    /// <param name="viewports">
    /// Requested extents or no viewports for simulation only.
    /// </param>
    public void Step(
        int frames,
        ReadOnlyMemory<byte> input,
        ScriptExecutionViewports viewports
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, 100_000);
        if (m_running)
        {
            throw new InvalidOperationException("Step requires a paused world.");
        }
        DrainSceneExchanges();
        CompleteSample();
        ClearPreview();
        long expected = checked(acknowledgedFrame + frames);
        ScriptExecutionReceipt receipt = m_supervisor.ControlAsync(
            RequireActive(),
            ScriptExecutionOperation.Step,
            frames,
            input,
            viewports
        ).GetAwaiter().GetResult();
        Accept(receipt);
        if (acknowledgedFrame != expected)
        {
            throw new InvalidOperationException("The worker did not acknowledge the requested step count.");
        }
        CommitSnapshot();
    }

    /// <summary>
    /// Admits a paused step without blocking the owner. PumpHierarchy publishes the acknowledgement and checkpoint.
    /// </summary>
    /// <param name="frames">
    /// Number of fixed steps in this submission.
    /// </param>
    /// <param name="input">
    /// Captures input only when the channel can accept the step.
    /// </param>
    /// <param name="viewports">
    /// Requested output extents.
    /// </param>
    /// <returns>
    /// False while another sample, inspection or checkpoint holds the world.
    /// </returns>
    public bool TrySubmitStep(
        int frames,
        Func<ReadOnlyMemory<byte>> input,
        ScriptExecutionViewports viewports
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, 100_000);
        PumpHierarchy();
        if (m_running || m_frozen || m_sceneAdmissionClosed || m_sample is not null || HasPendingSceneExchange()
            || m_backgroundCapture is not null || m_active is not { } identity
        ) {
            return false;
        }
        ClearPreview();
        m_sample = m_supervisor.ControlAsync(identity, ScriptExecutionOperation.Step, frames, input(), viewports);
        m_checkpointDirty = true;
        return true;
    }

    /// <summary>
    /// Advances the published generation with one detached input snapshot.
    /// </summary>
    /// <param name="deltaTime">
    /// Frame interval in seconds.
    /// </param>
    /// <param name="input">
    /// Bounded input for this frame only.
    /// </param>
    /// <param name="size">
    /// Requested Game View dimensions in pixels, or null for simulation only.
    /// </param>
    /// <returns>
    /// The latest completed image, or null when no image is available.
    /// </returns>
    public ScriptExecutionRenderedFrame? Advance(
        float deltaTime,
        ReadOnlyMemory<byte> input,
        (int width, int height)? size
    ) {
        if (m_controlled)
        {
            throw new InvalidOperationException("Use the Play barriers after starting the worker clock.");
        }
        (
            bool admitted,
            bool changed,
            ScriptExecutionRenderedFrame? output,
            ScriptExecutionTextInput? request
        ) = m_supervisor.AdvanceCoreAsync(
            RequireActive(),
            deltaTime,
            size,
            input,
            default,
            CancellationToken.None
        ).AsTask().GetAwaiter().GetResult();
        if (!admitted)
        {
            throw new InvalidOperationException("The published world rejected the frame.");
        }
        acknowledgedFrame++;
        textInput = request;
        m_hierarchyDirty |= changed;
        return output;
    }

    /// <summary>
    /// Reads detached simulation state without ticking or capturing scene contents.
    /// </summary>
    /// <returns>
    /// The currently published world's state.
    /// </returns>
    public ScriptExecutionWorldState ReadState()
        => m_supervisor.ReadWorldStateAsync(RequireActive()).AsTask().GetAwaiter().GetResult()
           ?? throw new InvalidOperationException("The published world has no readable state.");

    /// <summary>
    /// Reads a detached inspection page between simulation frames.
    /// </summary>
    /// <param name="page">
    /// World collection to inspect.
    /// </param>
    /// <param name="offset">
    /// Number of rows to skip.
    /// </param>
    /// <param name="count">
    /// Maximum number of rows to return.
    /// </param>
    /// <returns>
    /// Bounded JSON or null when the requested information is unavailable.
    /// </returns>
    public ValueTask<string?> ReadPageAsync(
        ScriptExecutionPage page,
        int offset,
        int count
    ) => m_supervisor.ReadPageAsync(RequireActive(), page, offset, count);

    /// <summary>
    /// Reads an inspectable value from the current worker between simulation frames.
    /// </summary>
    /// <param name="target">
    /// Persistent scene object identity.
    /// </param>
    /// <param name="name">
    /// Serialized member name.
    /// </param>
    /// <returns>
    /// The detached JSON value or null when the target or property is unavailable.
    /// </returns>
    public string? ReadProperty(
        Guid target,
        string name
    ) => m_supervisor.ReadPropertyAsync(RequireActive(), target, name).AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Samples an exact target at a paused simulation boundary for synchronous frame automation.
    /// </summary>
    /// <param name="identity">
    /// The generation that granted the reference.
    /// </param>
    /// <param name="target">
    /// The target's persistent and runtime identities.
    /// </param>
    /// <returns>
    /// Detached inspection data, or null if the exact target is no longer available.
    /// </returns>
    /// <remarks>
    /// Presentation queries must use the asynchronous inspection projection instead.
    /// </remarks>
    public ScriptExecutionInspection? ReadSceneInspection(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget target
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_active == identity && !m_running
               ? m_supervisor.ReadSceneInspectionAsync(identity, target).AsTask().GetAwaiter().GetResult()
               : null;
    }

    /// <summary>
    /// Sends one detached scene request to a specific published generation without following a replacement.
    /// </summary>
    /// <param name="identity">
    /// The generation observed when the operation was prepared.
    /// </param>
    /// <param name="request">
    /// The bounded scene request, including its request identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the admission wait. Once admitted the exchange drains even if the caller cancels.
    /// </param>
    /// <returns>
    /// The authoritative detached receipt, or an unknown outcome after interrupted delivery.
    /// </returns>
    /// <remarks>
    /// Only one hierarchy or edit exchange is queued at a time. New mutations are refused during handoff.
    /// </remarks>
    public ValueTask<ScriptExecutionSceneEditReceipt> ExchangeSceneEditAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneEdit request,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(request);
        ObserveSceneEdit();
        ObserveHierarchy();
        bool lookup = request.operation == ScriptExecutionSceneEditOperation.Lookup;
        bool propertyEdit = request.operation == ScriptExecutionSceneEditOperation.SetProperties && request.revisions.IsEmpty;
        bool live = propertyEdit && m_running;
        if (m_active != identity)
        {
            return ValueTask.FromResult(
                new ScriptExecutionSceneEditReceipt(
                    request.requestID,
                    lookup ? ScriptExecutionSceneEditState.OutcomeUnknown : ScriptExecutionSceneEditState.TargetUnavailable,
                    []
                )
            );
        }
        if (cancellationToken.IsCancellationRequested
            || m_sceneEdit is not null || !live && m_hierarchyRead is not null
            || m_sceneAdmissionClosed
            || !live && !m_presenting && m_sample is { IsCompleted: false }
            || !lookup && !(propertyEdit ? canSubmitPropertyEdit : canSubmitSceneEdit)
        ) {
            ScriptExecutionSceneEditState state = cancellationToken.IsCancellationRequested
                                                  ? ScriptExecutionSceneEditState.Canceled
                                                  : lookup
                                                    ? ScriptExecutionSceneEditState.OutcomeUnknown
                                                    : ScriptExecutionSceneEditState.Rejected;
            return ValueTask.FromResult(new ScriptExecutionSceneEditReceipt(request.requestID, state, []));
        }
        // A field write has no hierarchy precondition. Queue behind the current read and let the
        // worker validate the exact identity, permission, contract and expected value at application.
        Task? barrier = (Task?)m_hierarchyRead ?? m_backgroundCapture;
        Task<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> admitted = ExchangeAsync(barrier);
        m_sceneEdit = (admitted, !lookup, request.operation == ScriptExecutionSceneEditOperation.SetProperties);
        return ReadReceiptAsync(admitted);

        async Task<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> ExchangeAsync(Task? predecessor)
        {
            if (predecessor is not null)
            {
                await predecessor.ConfigureAwait(false);
            }
            return await m_supervisor.ExchangeSceneEditAsync(identity, request, cancellationToken).ConfigureAwait(false);
        }

        static async ValueTask<ScriptExecutionSceneEditReceipt> ReadReceiptAsync(
            Task<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> exchange
        ) => (await exchange.ConfigureAwait(false)).receipt;
    }

    /// <summary>
    /// Reads the detached hierarchy for the specified published generation.
    /// </summary>
    /// <param name="identity">
    /// The exact generation to read.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the admission wait. An admitted read drains on the connection.
    /// </param>
    /// <returns>
    /// The complete hierarchy after applying any incremental change, or null when unavailable.
    /// </returns>
    public ValueTask<ScriptExecutionHierarchy?> ReadHierarchyAsync(
        ScriptExecutionIdentity identity,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_active == identity && m_hierarchyRead is { IsCompleted: false } pending)
        {
            return new(pending.WaitAsync(cancellationToken));
        }
        if (m_active != identity || m_sceneAdmissionClosed || HasPendingSceneExchange()
            || m_sample is { IsCompleted: false } || m_backgroundCapture is { IsCompleted: false }
        ) {
            return ValueTask.FromResult<ScriptExecutionHierarchy?>(null);
        }
        ObserveHierarchy();
        m_hierarchyDirty = false;
        Task<ScriptExecutionHierarchy?> read = m_supervisor.ReadHierarchyAsync(identity, hierarchy, cancellationToken).AsTask();
        m_hierarchyRead = read;
        return new(read);
    }

    /// <summary>
    /// Observes completed hierarchy reads and schedules an update if the owner reports a change.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The execution session has retired.
    /// </exception>
    /// <remarks>
    /// Call on the Editor owner thread before submitting the next viewport sample. This method does not wait for IPC.
    /// </remarks>
    public void PumpHierarchy()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ulong previousEdit = sceneEditVersion;
        ObserveSceneEdit();
        ObserveHierarchy();
        if (m_active is not { } identity || m_sceneAdmissionClosed
            || HasPendingSceneExchange() || m_sample is { IsCompleted: false } || m_backgroundCapture is { IsCompleted: false }
        ) {
            return;
        }
        CompleteCapture();
        CompleteSample();
        if (m_hierarchyDirty)
        {
            _ = ReadHierarchyAsync(identity);
        }
        else if (m_checkpointDirty && !isPreparing && !isEditingProperties
                 && (m_running || previousEdit == sceneEditVersion)
        ) {
            // Give paused presentation the first turn after a mutation, including when no viewport is attached.
            m_backgroundCapture = m_supervisor.CaptureRecoveryAsync(identity);
        }
    }

    /// <summary>
    /// Attempts to schedule a detached inspection without waiting for worker traffic.
    /// </summary>
    /// <param name="identity">
    /// The generation that owns the inspected address.
    /// </param>
    /// <param name="target">
    /// The exact worker target.
    /// </param>
    /// <returns>
    /// The admitted read, or null when the connection cannot admit it now.
    /// </returns>
    public Task<ScriptExecutionInspection?>? TryReadSceneInspection(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget target
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        // Play can submit a sample before every inspection pump. Queue one exact-target
        // read behind it on the supervisor's serialized channel instead of waiting for an idle frame.
        if (m_active != identity || m_sceneAdmissionClosed || HasPendingSceneExchange()
            || m_preview is { lifetime.IsCancellationRequested: false }
            || m_hierarchyDirty || m_backgroundCapture is { IsCompleted: false }
        ) {
            return null;
        }
        Task<ScriptExecutionInspection?> read = m_supervisor.ReadSceneInspectionAsync(identity, target).AsTask();
        m_sceneRead = read;
        return read;
    }

    /// <summary>
    /// Admits one read of an exact Scene image on the active connection.
    /// </summary>
    /// <param name="identity">
    /// The generation that produced the displayed image.
    /// </param>
    /// <param name="pick">
    /// The image stamp and normalized content point.
    /// </param>
    /// <returns>
    /// Null when admission is closed. The task returns null for stale images or an empty target for a miss.
    /// </returns>
    public Task<ScriptExecutionSceneHit?>? TryPickScene(
        ScriptExecutionIdentity identity,
        ScriptExecutionScenePick pick
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_active != identity || m_sceneAdmissionClosed || HasPendingSceneExchange())
        {
            return null;
        }
        Task<ScriptExecutionSceneHit?> read = m_supervisor.PickSceneAsync(identity, pick);
        m_sceneRead = read;
        return read;
    }

    /// <summary>
    /// Replaces a failed generation from the last complete checkpoint and its original verified closure.
    /// The replacement stops at the restored frame. The owner decides whether to resume it.
    /// </summary>
    /// <returns>
    /// True after recovery or false while the current worker still owns the session.
    /// </returns>
    public bool RecoverIfFailed()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ScriptExecutionIdentity failed = RequireActive();
        if (m_supervisor.HasAuthority(failed))
        {
            return false;
        }
        recoveryReason = m_supervisor.FailureReason(failed);
        m_running = false;
        DrainOutstanding();
        Discard();
        if (!m_supervisor.RetireSessionAsync(m_sessionID).AsTask().GetAwaiter().GetResult())
        {
            throw new RetirementPendingException("The failed execution worker has not retired.");
        }
        ScriptExecutionSceneSet snapshot = m_committed ?? throw new InvalidOperationException("No committed checkpoint is available.");
        ScriptExecutionArtifacts deployment = m_deployment ?? throw new InvalidOperationException("No committed deployment is available.");
        m_generation = checked(m_generation + 1);
        ScriptExecutionIdentity candidate = next;
        ScriptExecutionArtifacts recovery = deployment.Retain();
        bool staged = m_supervisor.StageAsync(
            candidate,
            recovery,
            (
                channel,
                cancellationToken
            ) => recovery.RestoreAsync(channel, snapshot, cancellationToken)
        ).AsTask().GetAwaiter().GetResult();
        if (!staged)
        {
            throw new InvalidOperationException("The committed execution checkpoint could not be staged.");
        }
        ScriptExecutionHierarchy baseline = m_supervisor.ReadPreparedHierarchyAsync(candidate, CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (!m_supervisor.TryPublish(candidate, expectedActive: null))
        {
            throw new InvalidOperationException("The committed execution checkpoint could not be recovered.");
        }
        m_continuityStart = candidate.generation;
        m_active = candidate;
        m_initialCapture = true;
        ResetHierarchy(baseline);
        m_checkpointDirty = false;
        Accept(m_supervisor.ControlAsync(candidate, ScriptExecutionOperation.Pause).GetAwaiter().GetResult());
        m_lastCaptureFrame = acknowledgedFrame;
        return true;
    }

    /// <summary>
    /// Cancels a superseded preparation and confirms its retirement before another can start.
    /// </summary>
    public void Discard() => _ = Discard(wait: true);

    /// <summary>
    /// Begins or continues retirement at an owner-thread frame boundary without waiting for worker exit.
    /// Once started, only retry retirement or dispose the session.
    /// </summary>
    /// <returns>
    /// True after all exchanges, worker processes and deployment leases have been released.
    /// </returns>
    public bool TryRetire() => Retire(wait: false);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!Retire(wait: true))
        {
            throw new RetirementPendingException("The execution world is still retiring.");
        }
    }

    internal string projectDirectory => m_project.projectDirectory;
    internal ScriptCompilationResult? pendingCompilation => m_pendingCompilation;

    internal bool Discard(bool wait)
    {
        if (m_preparation is null) return true;

        m_discard ??= DiscardAsync(m_preparation);
        if (!wait && !m_discard.IsCompleted) return false;
        try
        {
            if (!m_discard.GetAwaiter().GetResult())
            {
                throw new RetirementPendingException("The execution candidate is still retiring.");
            }
            ClearPreparation();
            return true;
        }
        finally
        {
            m_discard = null;
        }
    }

    private ScriptExecutionIdentity next => new(m_supervisor.productBuildID, m_sessionID, m_generation);

    private bool Retire(bool wait)
    {
        if (m_disposed)
        {
            return true;
        }
        if (!wait && (HasPendingSceneExchange()
                      || m_sample is { IsCompleted: false }
                      || m_backgroundCapture is { IsCompleted: false })
        ) {
            return false;
        }
        DrainOutstanding();
        m_running = false;
        if (!Discard(wait))
        {
            return false;
        }
        // Withdraw the published world immediately. Its deployment stays pinned until process exit.
        m_active = null;
        ResetHierarchy();
        m_sessionExit ??= m_supervisor.RetireSessionAsync(m_sessionID).AsTask();
        if (!wait && !m_sessionExit.IsCompleted)
        {
            return false;
        }
        try
        {
            if (!m_sessionExit.GetAwaiter().GetResult())
            {
                return false;
            }
        }
        finally
        {
            m_sessionExit = null;
        }
        m_deployment?.Dispose();
        m_deployment = null;
        m_committed = null;
        m_disposed = true;
        return true;
    }

    private async Task<bool> DiscardAsync(Task<bool> preparation)
    {
        m_cancellation!.Cancel();
        if (m_frozen && m_running && m_active is { } current && m_supervisor.HasAuthority(current))
        {
            // The live worker can resume while the rejected candidate releases its process slot.
            m_sample = ChangeClockAsync(current, ScriptExecutionOperation.Resume, m_sample);
            m_frozen = false;
        }
        bool staged = m_refreshes != 0;
        try
        {
            staged |= await preparation.ConfigureAwait(false);
        }
        catch (Exception) when (preparation.IsCanceled || preparation.IsFaulted)
        {
            // The staging failure belongs to the superseded request. Confirm cleanup below.
        }
        return !staged || await m_supervisor.RetireInactiveAsync().ConfigureAwait(false);
    }

    private void StartClock()
    {
        ScriptExecutionIdentity identity = RequireActive();
        if (m_initialCapture && m_backgroundCapture is null)
        {
            // The first capture builds the generation's neutral scene graph. Queue it before Resume
            // so cold serialization cannot consume a running frame or advance the simulation clock.
            m_backgroundCapture = m_supervisor.CaptureRecoveryAsync(identity);
        }
        m_sample = m_supervisor.ControlAsync(identity, ScriptExecutionOperation.Resume);
    }

    private void CommitSnapshot()
    {
        CompleteCapture();
        FinishCapture(m_supervisor.CaptureRecoveryAsync(RequireActive()).GetAwaiter().GetResult());
    }

    private void FinishCapture(ScriptExecutionSceneSet? checkpoint)
    {
        // A declined snapshot consumes this request. Retry on the next edit, step or periodic checkpoint.
        m_checkpointDirty = false;
        if (checkpoint is null)
        {
            m_lastCaptureFrame = acknowledgedFrame;
            return;
        }
        m_initialCapture = false;
        m_committed = checkpoint;
        m_lastCaptureFrame = m_committed.capturedState!.frameCount;
    }

    private void CompleteCapture()
    {
        if (m_backgroundCapture is { } capture)
        {
            m_backgroundCapture = null;
            FinishCapture(capture.GetAwaiter().GetResult());
        }
    }

    private void DrainOutstanding()
    {
        DrainSceneExchanges();
        if (m_sample is { } sample)
        {
            try
            {
                CompleteSample();
            }
            catch (Exception) when (sample.IsFaulted || sample.IsCanceled)
            {
                // The generation is already being retired. Its final sample cannot be displayed.
            }
        }
        if (m_backgroundCapture is { } capture)
        {
            try
            {
                CompleteCapture();
            }
            catch (Exception) when (capture.IsCanceled || capture.IsFaulted)
            {
                // Recovery can only use a fully acknowledged snapshot.
            }
        }
    }

    private bool HasPendingSceneExchange()
        => HasPendingSceneMutationOrHierarchy() || m_sceneRead is { IsCompleted: false };

    private bool HasPendingSceneMutationOrHierarchy()
        => m_sceneEdit is { completion.IsCompleted: false } || m_hierarchyRead is { IsCompleted: false };

    private void DrainSceneExchanges()
    {
        DrainSceneExchange(m_sceneEdit?.completion);
        DrainSceneExchange(m_hierarchyRead);
        DrainSceneExchange(m_sceneRead);
        m_sceneRead = null;
        ObserveSceneEdit();
        ObserveHierarchy();
    }

    private void ObserveHierarchy()
    {
        if (m_hierarchyRead is not { IsCompleted: true } read)
        {
            return;
        }
        m_hierarchyRead = null;
        if (!read.IsCompletedSuccessfully)
        {
            _ = read.Exception;
            if (read.IsCanceled)
            {
                m_hierarchyDirty = true;
            }
            else
            {
                m_hierarchy = null;
            }
            return;
        }
        ScriptExecutionHierarchy? snapshot = read.Result;
        if (snapshot is null)
        {
            m_hierarchy = null;
        }
        else if (snapshot.identity == m_active && (hierarchy is null || snapshot.sequence > hierarchy.sequence))
        {
            m_hierarchy = snapshot;
        }
    }

    private void ResetHierarchy(ScriptExecutionHierarchy? baseline = null)
    {
        ClearPreview();
        m_propertyEdit = null;
        m_hierarchyRead = null;
        m_sceneRead = null;
        m_hierarchy = baseline;
        m_hierarchyDirty = baseline is null;
    }

    private void ObserveSceneEdit()
    {
        if (m_sceneEdit is not { completion.IsCompleted: true } edit)
        {
            return;
        }
        m_sceneEdit = null;
        if (m_backgroundCapture is { IsCompletedSuccessfully: false })
        {
            // The checkpoint failed before the edit could be sent. Its owner handles recovery or retirement.
            return;
        }
        CompleteCapture();
        if (edit.mutation && (!edit.completion.IsCompletedSuccessfully || edit.completion.Result.mayHaveChanged))
        {
            sceneEditVersion++;
            if (!isEditingProperties)
            {
                m_committed = null;
            }
            m_checkpointDirty = true;
            // A successful property receipt guarantees that the worker's scene presentation revisions did not change.
            m_hierarchyDirty |= !edit.properties || !edit.completion.IsCompletedSuccessfully
                                || edit.completion.Result.receipt.state != ScriptExecutionSceneEditState.Applied;
        }
    }

    private void ClearPreview()
    {
        if (m_preview is not null)
        {
            m_preview = null;
            m_pausedPresentation = null;
        }
    }

    private void CompleteSample()
    {
        if (m_sample is { } sample)
        {
            m_sample = null;
            m_presenting = false;
            Accept(sample.GetAwaiter().GetResult());
        }
    }

    private void Accept(ScriptExecutionReceipt receipt)
    {
        acknowledgedFrame = receipt.frame;
        presentedViewports = receipt.presentedViewports;
        textInput = receipt.textInput;
        m_hierarchyDirty |= receipt.changed;
        if (receipt.presentationPending)
        {
            m_pausedPresentation = null;
        }
    }

    // Preserve hierarchy notifications from an outstanding sample or pause across the clock barrier.
    private async Task<ScriptExecutionReceipt> ChangeClockAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionOperation operation,
        Task<ScriptExecutionReceipt>? previous
    ) {
        bool changed = previous is not null && (await previous.ConfigureAwait(false)).changed;
        ScriptExecutionReceipt receipt = await m_supervisor.ControlAsync(identity, operation).ConfigureAwait(false);
        return receipt with { changed = changed || receipt.changed };
    }

    private ScriptExecutionIdentity RequireActive()
        => m_active ?? throw new InvalidOperationException("The execution world is not published.");

    private async Task<bool> RefreshAsync(
        ScriptExecutionIdentity source,
        ScriptExecutionIdentity candidate,
        Task<ScriptExecutionReceipt>? pause,
        CancellationToken cancellationToken
    ) {
        if (pause is not null)
        {
            await pause.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        ScriptExecutionCheckpoint checkpoint = await CaptureAsync(source).ConfigureAwait(false);
        m_pendingSnapshot = checkpoint.sceneSet;
        return await CompleteHandoffAsync(
            candidate,
            m_supervisor.RefreshHandoffAsync(candidate, checkpoint, cancellationToken),
            cancellationToken
        ).ConfigureAwait(false);
    }

    private async Task<bool> CompleteHandoffAsync(
        ScriptExecutionIdentity candidate,
        ValueTask<bool> preparation,
        CancellationToken cancellationToken
    ) {
        if (!await preparation.ConfigureAwait(false))
        {
            return false;
        }
        m_pendingHierarchy = await m_supervisor.ReadPreparedHierarchyAsync(candidate, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // Superseding the candidate must not interrupt a framed exchange on the live connection.
    private async Task<ScriptExecutionCheckpoint> CaptureAsync(ScriptExecutionIdentity source)
        => await m_supervisor.CaptureCheckpointAsync(source).ConfigureAwait(false)
           ?? throw new InvalidOperationException(
               m_supervisor.GetSnapshotWarnings(source).checkpoint ?? "The active world could not provide a live checkpoint."
           );

    private void ClearPreparation()
    {
        m_rejection = null;
        m_cancellation!.Dispose();
        m_cancellation = null;
        m_preparation = null;
        m_pendingCompilation = null;
        m_refreshes = 0;
        m_frozen = false;
        m_sceneAdmissionClosed = false;
        m_pendingSnapshot = null;
        m_pendingHierarchy = null;
    }

    private static void DrainSceneExchange(Task? exchange)
    {
        if (exchange is not null)
        {
            try
            {
                exchange.GetAwaiter().GetResult();
            }
            catch (Exception) when (exchange.IsCanceled || exchange.IsFaulted)
            {
                // The original caller observes this result; retiring the generation must still continue.
            }
        }
    }

    private sealed class PropertyEdit(ScriptExecutionSession session) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (session.m_propertyEdit == this)
            {
                session.m_propertyEdit = null;
            }
        }
    }
}
