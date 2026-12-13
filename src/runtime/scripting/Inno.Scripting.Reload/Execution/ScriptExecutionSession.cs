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
    private string? m_revision;
    private ScriptCompilationResult? m_pendingCompilation;
    private Task<bool>? m_preparation;
    private Task<bool>? m_discard;
    private CancellationTokenSource? m_cancellation;
    private ScriptExecutionIdentity? m_active;
    private bool m_presentationDirty;
    private ScriptExecutionSceneSet? m_readyPresentation;
    private bool m_disposed;
    private bool m_running;
    private Task<ScriptExecutionReceipt>? m_sample;
    private int m_refreshes;
    private bool m_frozen;
    private bool m_controlled;
    private ScriptExecutionSceneSet? m_pendingSnapshot;
    private ScriptExecutionSceneSet? m_committed;
    private ScriptExecutionArtifacts? m_deployment;
    private Task<ScriptExecutionCheckpoint?>? m_backgroundCapture;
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
    /// Gets the ready dimensions of this generation's interactive surface.
    /// </summary>
    public (int width, int height)? presentedSize { get; private set; }

    /// <summary>
    /// Gets the most recent frame's text control request, scoped to this world.
    /// </summary>
    public ScriptExecutionTextInput? textInput { get; private set; }

    /// <summary>
    /// Gets the published identity, or null before initial publication and after retirement.
    /// </summary>
    public ScriptExecutionIdentity? active => m_active;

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
    /// Waits for worker preparation when the caller must enter a synchronous Play test scope.
    /// Ordinary actions poll <see cref="TryPublish"/> at the frame boundary instead.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels this wait. Other pending previews may still need the same preparation.
    /// </param>
    public void WaitForPreparation(CancellationToken cancellationToken)
        => m_preparation?.WaitAsync(cancellationToken).GetAwaiter().GetResult();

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
        if (isPreparing || (m_active is null) != (initialScenes is not null))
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
            return await m_supervisor.StageCompilationHandoffAsync(
                candidate,
                m_project.projectDirectory,
                compilation,
                checkpoint,
                pack,
                cancellationToken
            ).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Publishes a ready candidate at the current frame, refreshing it if simulation advanced during preparation.
    /// </summary>
    /// <returns>
    /// False while preparation continues. True when the requested generation is authoritative.
    /// </returns>
    public bool TryPublish()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_preparation is null)
        {
            return m_active is { } current && m_supervisor.HasAuthority(current);
        }
        if (!m_preparation.IsCompleted)
        {
            return false;
        }
        try
        {
            if (!m_preparation.GetAwaiter().GetResult())
            {
                throw new InvalidOperationException("The project worker slot was unavailable.");
            }
            m_cancellation!.Token.ThrowIfCancellationRequested();
            if (m_running && !m_frozen)
            {
                m_frozen = true;
                ScriptExecutionIdentity source = RequireActive();
                m_sample = ChangeClockAsync(source, ScriptExecutionOperation.Pause, m_sample);
                m_refreshes++;
                m_preparation = RefreshAsync(source, next, m_sample, m_cancellation.Token);
                return false;
            }
            if (m_sample is { IsCompleted: false } || m_backgroundCapture is { IsCompleted: false })
            {
                return false;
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
                return false;
            }
            m_active = next;
            ScriptExecutionArtifacts? previous = m_deployment;
            m_deployment = m_supervisor.RetainDeployment(next);
            m_committed = m_pendingSnapshot;
            if (m_committed?.capturedState is { } inherited)
            {
                acknowledgedFrame = inherited.frameCount;
                m_lastCaptureFrame = inherited.frameCount;
            }
            if (m_presentationDirty || m_readyPresentation is not null)
            {
                m_readyPresentation = m_committed;
                m_presentationDirty = false;
            }
            previous?.Dispose();
            presentedSize = m_committed?.outputSize;
            textInput = null;
            retirement = previousExit;
            m_revision = m_pendingCompilation!.outputDirectory;
            ClearPreparation();
            if (m_running)
            {
                // The worker has already acknowledged its first surface. Poll observes the clock receipt.
                m_sample = m_supervisor.ControlAsync(RequireActive(), ScriptExecutionOperation.Resume);
            }
            return true;
        }
        catch
        {
            Discard();
            throw;
        }
    }

    /// <summary>
    /// Starts autonomous Play on the worker owner thread after publication.
    /// </summary>
    public void Resume()
    {
        CompleteSample();
        m_controlled = true;
        if (!m_frozen)
        {
            Accept(m_supervisor.ControlAsync(RequireActive(), ScriptExecutionOperation.Resume).GetAwaiter().GetResult());
        }
        m_running = true;
    }

    /// <summary>
    /// Drains accepted input and waits for the worker to stop between frames.
    /// </summary>
    public void Pause()
    {
        CompleteCapture();
        CompleteSample();
        Accept(m_supervisor.ControlAsync(RequireActive(), ScriptExecutionOperation.Pause).GetAwaiter().GetResult());
        m_running = false;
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
        if (m_sample is { IsCompleted: false })
        {
            return false;
        }
        if (m_backgroundCapture is { IsCompleted: false })
        {
            return false;
        }
        // A pending presentation capture precedes the latest sample on the worker channel.
        CompleteCapture();
        CompleteSample();
        if (!m_running || m_frozen || m_discard is null && m_preparation is { IsCompleted: true })
        {
            return false;
        }
        if (!isPreparing && acknowledgedFrame - m_lastCaptureFrame >= 120)
        {
            m_lastCaptureFrame = acknowledgedFrame;
            m_backgroundCapture = m_supervisor.CaptureCheckpointAsync(RequireActive()).AsTask();
            return false;
        }
        return true;
    }

    /// <summary>
    /// Submits detached viewport input without waiting for a frame. Call after a successful poll.
    /// </summary>
    /// <param name="input">
    /// The bounded input snapshot for one worker frame.
    /// </param>
    /// <param name="size">
    /// Surface extent or null for a hidden viewport.
    /// </param>
    public void Sample(
        ReadOnlyMemory<byte> input,
        (int width, int height)? size
    ) {
        if (!m_running || m_frozen || m_sample is not null)
        {
            throw new InvalidOperationException("Play is paused or a sample is still outstanding.");
        }
        m_sample = m_supervisor.ControlAsync(
            RequireActive(),
            ScriptExecutionOperation.Sample,
            input: input,
            size: size.GetValueOrDefault()
        );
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
    /// <param name="size">
    /// Requested surface size or null for simulation only.
    /// </param>
    public void Step(
        int frames,
        ReadOnlyMemory<byte> input,
        (int width, int height)? size
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, 100_000);
        if (m_running)
        {
            throw new InvalidOperationException("Step requires a paused world.");
        }
        long expected = checked(acknowledgedFrame + frames);
        ScriptExecutionReceipt receipt = m_supervisor.ControlAsync(
            RequireActive(),
            ScriptExecutionOperation.Step,
            frames,
            input,
            size.GetValueOrDefault()
        ).GetAwaiter().GetResult();
        Accept(receipt);
        if (acknowledgedFrame != expected)
        {
            throw new InvalidOperationException("The worker did not acknowledge the requested step count.");
        }
        CommitSnapshot();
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
        m_presentationDirty |= changed;
        return output;
    }

    /// <summary>
    /// Consumes pending Play hierarchy changes between frames. A rejected capture stays pending.
    /// </summary>
    /// <returns>
    /// The latest detached scenes, or null when unchanged or temporarily unavailable.
    /// </returns>
    public ScriptExecutionSceneSet? CaptureChangedScenes()
    {
        if (m_presentationDirty)
        {
            if (m_running)
            {
                m_backgroundCapture ??= m_supervisor.CaptureCheckpointAsync(RequireActive()).AsTask();
            }
            else
            {
                CommitSnapshot();
            }
        }
        ScriptExecutionSceneSet? snapshot = m_readyPresentation;
        m_readyPresentation = null;
        return snapshot;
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
    /// Exchanges serialized object properties with the published Play generation on the Editor owner thread.
    /// A committed edit invalidates earlier checkpoints even while simulation is paused.
    /// </summary>
    /// <param name="target">
    /// The object's persistent identity in the active world.
    /// </param>
    /// <param name="changes">
    /// Encoded property changes, or empty memory to capture current properties.
    /// </param>
    /// <returns>
    /// Detached property bytes for a read, or empty memory for a committed edit.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The world is unavailable or rejected the request.
    /// </exception>
    public ReadOnlyMemory<byte> InspectObject(
        Guid target,
        ReadOnlyMemory<byte> changes
    ) {
        ReadOnlyMemory<byte> result = m_supervisor.InspectObjectAsync(RequireActive(), target, changes)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (!changes.IsEmpty)
        {
            CompleteCapture();
            // A rejected recapture must never reinstate the pre-edit recovery receipt.
            m_committed = null;
            m_presentationDirty |= m_readyPresentation is not null;
            m_readyPresentation = null;
            CommitSnapshot();
        }
        return result;
    }

    /// <summary>
    /// Exchanges one opaque Animation controller query with the published Play generation on the Editor owner thread.
    /// A committed edit invalidates earlier checkpoints even while simulation is paused.
    /// </summary>
    /// <param name="query">
    /// The bounded serialized query owned by the Animation adapters.
    /// </param>
    /// <param name="edit">
    /// Whether the query may change or start playback.
    /// </param>
    /// <returns>
    /// The detached serialized observation, or null when the generation or playback rejected the query.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// No generation is active.
    /// </exception>
    public ReadOnlyMemory<byte>? InspectAnimation(
        ReadOnlyMemory<byte> query,
        bool edit
    ) {
        ReadOnlyMemory<byte>? result = m_supervisor.InspectAnimationAsync(RequireActive(), query, edit)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (edit && result is not null)
        {
            CompleteCapture();
            m_committed = null;
            m_presentationDirty |= m_readyPresentation is not null;
            m_readyPresentation = null;
            CommitSnapshot();
        }
        return result;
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
        if (!staged || !m_supervisor.TryPublish(candidate, expectedActive: null))
        {
            throw new InvalidOperationException("The committed execution checkpoint could not be recovered.");
        }
        m_active = candidate;
        m_readyPresentation = null;
        m_presentationDirty = true;
        Accept(m_supervisor.ControlAsync(candidate, ScriptExecutionOperation.Pause).GetAwaiter().GetResult());
        m_lastCaptureFrame = acknowledgedFrame;
        return true;
    }

    /// <summary>
    /// Cancels a superseded preparation and confirms its retirement before another can start.
    /// </summary>
    public void Discard() => _ = Discard(wait: true);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        DrainOutstanding();
        m_running = false;
        Discard();
        if (!m_supervisor.RetireSessionAsync(m_sessionID).AsTask().GetAwaiter().GetResult())
        {
            throw new RetirementPendingException("The execution world is still retiring.");
        }
        m_deployment?.Dispose();
        m_deployment = null;
        m_committed = null;
        m_readyPresentation = null;
        m_active = null;
        m_disposed = true;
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

    private void CommitSnapshot()
    {
        CompleteCapture();
        ScriptExecutionCheckpoint? checkpoint = m_supervisor.CaptureCheckpointAsync(RequireActive()).AsTask().GetAwaiter().GetResult();
        if (checkpoint is not null)
        {
            CommitCapture(checkpoint);
        }
    }

    private void CommitCapture(ScriptExecutionCheckpoint checkpoint)
    {
        m_committed = checkpoint.sceneSet;
        m_lastCaptureFrame = m_committed.capturedState!.frameCount;
        if (m_presentationDirty || m_readyPresentation is not null)
        {
            m_readyPresentation = m_committed;
            m_presentationDirty = false;
        }
    }

    private void CompleteCapture()
    {
        if (m_backgroundCapture is { } capture)
        {
            m_backgroundCapture = null;
            if (capture.GetAwaiter().GetResult() is { } checkpoint && checkpoint.identity == m_active)
            {
                CommitCapture(checkpoint);
            }
        }
    }

    private void DrainOutstanding()
    {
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

    private void CompleteSample()
    {
        if (m_sample is { } sample)
        {
            m_sample = null;
            Accept(sample.GetAwaiter().GetResult());
        }
    }

    private void Accept(ScriptExecutionReceipt receipt)
    {
        acknowledgedFrame = receipt.frame;
        presentedSize = receipt.presentedSize;
        textInput = receipt.textInput;
        m_presentationDirty |= receipt.changed;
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
        return await m_supervisor.RefreshHandoffAsync(candidate, checkpoint, cancellationToken).ConfigureAwait(false);
    }

    // Superseding the candidate must not interrupt a framed exchange on the live connection.
    private async Task<ScriptExecutionCheckpoint> CaptureAsync(ScriptExecutionIdentity source)
        => await m_supervisor.CaptureCheckpointAsync(source).ConfigureAwait(false)
           ?? throw new InvalidOperationException("The active world could not provide a live checkpoint.");

    private void ClearPreparation()
    {
        m_cancellation!.Dispose();
        m_cancellation = null;
        m_preparation = null;
        m_pendingCompilation = null;
        m_refreshes = 0;
        m_frozen = false;
        m_pendingSnapshot = null;
    }
}
