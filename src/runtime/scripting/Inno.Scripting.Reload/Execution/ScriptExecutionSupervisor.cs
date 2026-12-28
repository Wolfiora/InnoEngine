using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Owns one active execution process and one staging or retiring process for an Editor.
/// Slots and their artifact leases remain owned until process exit is confirmed.
/// </summary>
public sealed class ScriptExecutionSupervisor : IAsyncDisposable
{
    private static readonly TimeSpan PREPARATION_TIMEOUT = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FRAME_TIMEOUT = TimeSpan.FromSeconds(5);

    private readonly ScriptExecutionFrame m_frames = new();
    private readonly ScriptWorkerBudget m_workerBudget;
    private readonly Func<ProcessStartInfo> m_launch;
    private readonly Action<ScriptExecutionIdentity, Process, ReadOnlyMemory<byte>>? m_receivePresentation;
    private readonly Action<ScriptExecutionIdentity>? m_retirePresentation;
    private readonly SemaphoreSlim m_commands = new(1, 1);
    private readonly SemaphoreSlim m_changes = new(1, 1);
    private readonly object m_standbySync = new();
    private readonly Guid m_productBuildID;
    private ProcessSlot? m_active;
    private (ScriptExecutionIdentity id, string reason)? m_lastFailure;
    private ProcessSlot? m_secondary;
    private Task? m_secondaryRetirement;
    private ScriptExecutionIdentity? m_published;
    private bool m_candidateReady;
    private volatile bool m_closing;
    private bool m_standbyPrepared;
    private (ScriptExecutionProcess process, IDisposable claim)? m_standby;

    /// <summary>
    /// Creates the process owner for the installed Editor build.
    /// </summary>
    /// <param name="productBuildID">
    /// The shipped Editor entry's build identity.
    /// </param>
    /// <param name="launch">
    /// Creates fresh launch options for the matching product entry. The supervisor appends the private worker role.
    /// </param>
    public ScriptExecutionSupervisor(
        Guid productBuildID,
        Func<ProcessStartInfo> launch
    ) : this(productBuildID, launch, new ScriptWorkerBudget()) {}

    /// <summary>
    /// Creates a supervisor that shares an Editor's replacement capacity with Authoring.
    /// </summary>
    /// <param name="productBuildID">
    /// The shipped Editor entry's build identity.
    /// </param>
    /// <param name="launch">
    /// Creates fresh launch options for the matching product entry.
    /// </param>
    /// <param name="workerBudget">
    /// The project-owned budget shared with the Authoring role.
    /// </param>
    /// <param name="receivePresentation">
    /// Optional platform consumer of opaque presentation metadata from the authenticated worker.
    /// The process is borrowed only during the callback.
    /// </param>
    /// <param name="retirePresentation">
    /// Drops pending presentation for a generation after its process has exited.
    /// </param>
    public ScriptExecutionSupervisor(
        Guid productBuildID,
        Func<ProcessStartInfo> launch,
        ScriptWorkerBudget workerBudget,
        Action<ScriptExecutionIdentity, Process, ReadOnlyMemory<byte>>? receivePresentation = null,
        Action<ScriptExecutionIdentity>? retirePresentation = null
    ) {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(workerBudget);
        m_workerBudget = workerBudget;
        m_productBuildID = productBuildID;
        m_launch = launch;
        m_receivePresentation = receivePresentation;
        m_retirePresentation = retirePresentation;
    }

    /// <summary>
    /// Gets the installed build identity shared with every worker launched by this supervisor.
    /// </summary>
    public Guid productBuildID => m_productBuildID;

    /// <summary>
    /// Creates an independently retired audition owner sharing the project's existing execution budget.
    /// </summary>
    /// <returns>
    /// An owner with no published generation.
    /// </returns>
    public ScriptExecutionSupervisor CreateAuditionOwner() => new(m_productBuildID, m_launch, m_workerBudget);

    /// <summary>
    /// Exchanges an audition operation only with the matching published worker.
    /// </summary>
    /// <param name="identity">
    /// The exact authenticated execution generation.
    /// </param>
    /// <param name="operation">
    /// The operation byte and asset identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange and revokes a failed connection.
    /// </param>
    /// <returns>
    /// The detached audition state, or null after revocation.
    /// </returns>
    public async ValueTask<ReadOnlyMemory<byte>?> ExchangeAuditionAsync(
        ScriptExecutionIdentity identity,
        ReadOnlyMemory<byte> operation,
        CancellationToken cancellationToken = default
    ) => (await ExchangeWorldAsync(
        identity,
        ScriptExecutionWorldCommand.AuditionAudio,
        input: operation,
        cancellationToken: cancellationToken
    ).ConfigureAwait(false)).audition;

    /// <summary>
    /// Starts and prepares a candidate while the existing generation remains authoritative.
    /// </summary>
    /// <param name="identity">
    /// The candidate's exact product, project session and generation.
    /// </param>
    /// <param name="artifactLease">
    /// An owned artifact lease transferred on invocation, including on cancellation or rejection.
    /// </param>
    /// <param name="prepare">
    /// Sends and validates the candidate's frozen inputs through its authenticated connection.
    /// Preparation must observe cancellation before returning its artifact lease to this owner.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation and triggers candidate retirement.
    /// </param>
    /// <returns>
    /// True when this candidate was prepared, or false when the slot is occupied or the generation is stale.
    /// </returns>
    public ValueTask<bool> StageAsync(
        ScriptExecutionIdentity identity,
        IDisposable artifactLease,
        Func<ScriptExecutionChannel, CancellationToken, Task> prepare,
        CancellationToken cancellationToken = default
    ) => StageCoreAsync(identity, artifactLease, prepare, checkpoint: null, cancellationToken);

    /// <summary>
    /// Prepares a candidate and restores a live checkpoint before making it eligible for publication.
    /// </summary>
    /// <param name="identity">
    /// The candidate's exact product, project session and generation.
    /// </param>
    /// <param name="artifactLease">
    /// The artifact lease transferred on invocation, including when the checkpoint is declined.
    /// </param>
    /// <param name="prepare">
    /// Sends and validates the candidate's frozen artifact inputs before checkpoint restoration.
    /// </param>
    /// <param name="checkpoint">
    /// A checkpoint issued by this supervisor for the same project session.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation and triggers candidate retirement.
    /// </param>
    /// <returns>
    /// True if the candidate restored the checkpoint. Publication also requires the source frame to remain current.
    /// </returns>
    public ValueTask<bool> StageHandoffAsync(
        ScriptExecutionIdentity identity,
        IDisposable artifactLease,
        Func<ScriptExecutionChannel, CancellationToken, Task> prepare,
        ScriptExecutionCheckpoint checkpoint,
        CancellationToken cancellationToken = default
    ) => StageCoreAsync(identity, artifactLease, prepare, checkpoint, cancellationToken);

    /// <summary>
    /// Prepares the complete script closure and initializes an empty worker world.
    /// </summary>
    /// <param name="identity">
    /// The candidate's product, session and generation.
    /// </param>
    /// <param name="projectDirectory">
    /// The project directory shared with this worker launch.
    /// </param>
    /// <param name="compilation">
    /// The successful compiler result whose artifact fingerprints must match.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation and retires the candidate.
    /// </param>
    /// <returns>
    /// True when the loaded candidate is ready for publication.
    /// </returns>
    public ValueTask<bool> StageCompilationAsync(
        ScriptExecutionIdentity identity,
        string projectDirectory,
        ScriptCompilationResult compilation,
        CancellationToken cancellationToken = default
    ) => StageCompilationAsync(
        identity,
        projectDirectory,
        compilation,
        new ScriptExecutionSceneSet(null, []),
        contentPackPath: null,
        cancellationToken
    );

    /// <summary>
    /// Prepares the compiled generation and restores its initial runtime scene set.
    /// </summary>
    /// <param name="identity">
    /// The candidate's product, session and generation.
    /// </param>
    /// <param name="projectDirectory">
    /// The project directory shared with this worker launch.
    /// </param>
    /// <param name="compilation">
    /// The successful compiler result whose artifact fingerprints must match.
    /// </param>
    /// <param name="sceneSet">
    /// The detached scene set that must be restored before publication.
    /// </param>
    /// <param name="contentPackPath">
    /// The optional immutable runtime content pack named by its SHA-256 identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation and retires the candidate.
    /// </param>
    /// <returns>
    /// True when the candidate has completed all requested preparation.
    /// </returns>
    public ValueTask<bool> StageCompilationAsync(
        ScriptExecutionIdentity identity,
        string projectDirectory,
        ScriptCompilationResult compilation,
        ScriptExecutionSceneSet sceneSet,
        string? contentPackPath = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(sceneSet);
        return StageCompilationCoreAsync(
            identity,
            projectDirectory,
            compilation,
            sceneSet,
            checkpoint: null,
            contentPackPath,
            cancellationToken
        );
    }

    /// <summary>
    /// Prepares the compiled generation and restores the live world captured by this supervisor.
    /// </summary>
    /// <param name="identity">
    /// The candidate's product, session and generation.
    /// </param>
    /// <param name="projectDirectory">
    /// The project directory shared with this worker launch.
    /// </param>
    /// <param name="compilation">
    /// The successful compiler result whose artifact fingerprints must match.
    /// </param>
    /// <param name="checkpoint">
    /// The source worker's captured world and simulation progress.
    /// </param>
    /// <param name="contentPackPath">
    /// The optional immutable runtime content pack named by its SHA-256 identity.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation and retires the candidate.
    /// </param>
    /// <returns>
    /// True when the candidate has restored the checkpoint. Its source must still be current at publication.
    /// </returns>
    public ValueTask<bool> StageCompilationHandoffAsync(
        ScriptExecutionIdentity identity,
        string projectDirectory,
        ScriptCompilationResult compilation,
        ScriptExecutionCheckpoint checkpoint,
        string? contentPackPath = null,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(checkpoint);
        return StageCompilationCoreAsync(
            identity,
            projectDirectory,
            compilation,
            sceneSet: null,
            checkpoint,
            contentPackPath,
            cancellationToken
        );
    }

    /// <summary>
    /// Replaces the prepared candidate's scenes from a more recent live checkpoint without restarting it.
    /// </summary>
    /// <param name="candidate">
    /// The exact unpublished generation staged by this supervisor.
    /// </param>
    /// <param name="checkpoint">
    /// A checkpoint issued by the current active worker for the candidate's project session.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange and retires the candidate if restoration already began.
    /// </param>
    /// <returns>
    /// True after the candidate has restored the checkpoint. A busy supervisor or mismatched identity returns false.
    /// </returns>
    public async ValueTask<bool> RefreshHandoffAsync(
        ScriptExecutionIdentity candidate,
        ScriptExecutionCheckpoint checkpoint,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!await m_changes.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }
        try
        {
            if (m_closing || !m_candidateReady || m_secondary is not { } next || next.identity != candidate
                || next.process.hasExited || m_active?.captureSource != checkpoint.source
                || candidate.sessionID != checkpoint.identity.sessionID || next.sourceVersion > checkpoint.version
            ) {
                return false;
            }
            using CancellationTokenSource refresh = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            refresh.CancelAfter(FRAME_TIMEOUT);
            try
            {
                await m_frames.RestorePreparationAsync(
                    next.channel!,
                    checkpoint.sceneSet,
                    next.journal,
                    refresh.Token
                ).ConfigureAwait(false);
                refresh.Token.ThrowIfCancellationRequested();
                next.checkpointSource = checkpoint.source;
                next.sourceVersion = checkpoint.version;
                return true;
            }
            catch (Exception restoreFailure)
            {
                try
                {
                    await RetireSecondaryAsync().ConfigureAwait(false);
                }
                catch (Exception retirementFailure)
                {
                    throw new AggregateException(restoreFailure, retirementFailure);
                }
                throw;
            }
        }
        finally
        {
            m_changes.Release();
        }
    }

    /// <summary>
    /// Publishes the prepared candidate at the caller's owner-thread safe point.
    /// The replaced process loses authority synchronously and begins retiring outside the safe point.
    /// </summary>
    /// <param name="candidate">
    /// The exact candidate accepted by the owner for publication.
    /// </param>
    /// <param name="expectedActive">
    /// The active generation that the owner prepared to replace, or null for initial publication.
    /// </param>
    /// <returns>
    /// True if authority transferred, or false when publication is currently unavailable.
    /// </returns>
    /// <remarks>
    /// Replacing a live generation of the same session after an admitted frame requires its current checkpoint.
    /// </remarks>
    public bool TryPublish(
        ScriptExecutionIdentity candidate,
        ScriptExecutionIdentity? expectedActive
    ) => TryPublishWithRetirement(candidate, expectedActive, out _, out _);

    /// <summary>
    /// Determines whether this generation may submit authoritative changes.
    /// The receiving owner must check the identity within its commit boundary.
    /// </summary>
    /// <param name="identity">
    /// The authenticated identity of the process that submitted the change.
    /// </param>
    /// <returns>
    /// True if the identity is published and its process remains live.
    /// </returns>
    public bool HasAuthority(ScriptExecutionIdentity identity)
        => !m_closing
           && Volatile.Read(ref m_active) is { } active
           && active.identity == identity
           && active.acceptsExchanges
           && !active.process.hasExited;

    /// <summary>
    /// Advances the published worker's world with at most one frame outstanding on its connection.
    /// </summary>
    /// <param name="identity">
    /// The exact published generation expected by the caller.
    /// </param>
    /// <param name="deltaTime">
    /// The non-negative finite elapsed time in seconds.
    /// </param>
    /// <param name="input">
    /// The detached input snapshot, valid until the frame exchange completes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the frame. A failed exchange revokes the worker's authority and begins retirement.
    /// </param>
    /// <returns>
    /// True once the frame completes, or false when the generation is unavailable or already advancing a frame.
    /// </returns>
    public async ValueTask<bool> AdvanceFrameAsync(
        ScriptExecutionIdentity identity,
        float deltaTime,
        ReadOnlyMemory<byte> input = default,
        CancellationToken cancellationToken = default
    ) => (await AdvanceCoreAsync(identity, deltaTime, null, input, default, cancellationToken)
        .ConfigureAwait(false)).admitted;

    /// <summary>
    /// Advances the published world and accepts at most one completed game image.
    /// </summary>
    /// <param name="identity">
    /// The exact published generation expected by the caller.
    /// </param>
    /// <param name="deltaTime">
    /// The non-negative finite elapsed time in seconds.
    /// </param>
    /// <param name="size">
    /// Requested Game View dimensions in pixels within the detached image budget.
    /// </param>
    /// <param name="input">
    /// The detached input snapshot, valid until the frame exchange completes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the frame and revokes the generation on a failed exchange.
    /// </param>
    /// <returns>
    /// Whether the frame was admitted, and a detached image if one is ready.
    /// The receiving owner must recheck authority when presenting the image.
    /// </returns>
    public async ValueTask<(bool admitted, ScriptExecutionRenderedFrame? output)> AdvanceWithOutputAsync(
        ScriptExecutionIdentity identity,
        float deltaTime,
        (int width, int height) size,
        ReadOnlyMemory<byte> input = default,
        CancellationToken cancellationToken = default
    ) {
        (bool admitted, _, ScriptExecutionRenderedFrame? output, _) = await AdvanceCoreAsync(
            identity,
            deltaTime,
            size,
            input,
            default,
            cancellationToken
        ).ConfigureAwait(false);
        return (admitted, output);
    }

    /// <summary>
    /// Captures the published world's detached scene set between simulation frames.
    /// </summary>
    /// <param name="identity">
    /// The exact published generation expected by the caller.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A failed exchange revokes authority and begins retirement.
    /// </param>
    /// <returns>
    /// A point-in-time checkpoint, or null if admission or capture was declined.
    /// </returns>
    public async ValueTask<ScriptExecutionCheckpoint?> CaptureCheckpointAsync(
        ScriptExecutionIdentity identity,
        CancellationToken cancellationToken = default
    ) => (await ExchangeWorldAsync(identity, ScriptExecutionWorldCommand.Capture, cancellationToken: cancellationToken)
        .ConfigureAwait(false)).checkpoint;

    /// <summary>
    /// Reads simulation counters and loaded scene identities from the published worker between frames.
    /// </summary>
    /// <param name="identity">
    /// The exact published generation expected by the caller.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange. A failed exchange revokes authority and begins retirement.
    /// </param>
    /// <returns>
    /// The detached world state, or null when the generation or snapshot is unavailable.
    /// </returns>
    public async ValueTask<ScriptExecutionWorldState?> ReadWorldStateAsync(
        ScriptExecutionIdentity identity,
        CancellationToken cancellationToken = default
    ) => (await ExchangeWorldAsync(identity, ScriptExecutionWorldCommand.ReadState, cancellationToken: cancellationToken)
        .ConfigureAwait(false)).state;

    /// <summary>
    /// Starts the worker of the first staging ahead of demand. Later calls and later stagings start nothing.
    /// </summary>
    /// <remarks>
    /// The standby holds an Execution place in the worker budget but no generation or artifact lease. The first
    /// staging adopts the process with its place; disposal retires an unused one. Nothing starts when the budget
    /// has no free Execution place or Jobs admits a single process.
    /// </remarks>
    public void PrepareStandby()
    {
        lock (m_standbySync)
        {
            if (m_standbyPrepared || m_closing)
            {
                return;
            }
            m_standbyPrepared = true;
            // One process unit must stay free for the SDK evaluation of the first script check.
            if (JobResourceManager.instance.processCapacity == 1)
            {
                return;
            }
            if (!m_workerBudget.TryReserveExecution(out IDisposable? claim))
            {
                return;
            }
            try
            {
                m_standby = (ScriptExecutionProcess.Start(m_launch(), m_workerBudget.admissionGroup), claim);
            }
            catch
            {
                claim.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Cancels an unpublished candidate or retires the previous generation after publication.
    /// </summary>
    /// <returns>
    /// True if the slot is free when the operation completes, or false if another operation is using it.
    /// Termination failure retains the process slot and its lease.
    /// </returns>
    public async ValueTask<bool> RetireInactiveAsync()
    {
        if (!await m_changes.WaitAsync(0).ConfigureAwait(false))
        {
            return false;
        }
        try
        {
            await RetireSecondaryAsync().ConfigureAwait(false);
            return true;
        }
        finally
        {
            m_changes.Release();
        }
    }

    /// <summary>
    /// Stops the specified world at an owner-thread safe point and confirms its workers have exited.
    /// The supervisor remains available for another world.
    /// </summary>
    /// <param name="sessionID">
    /// The identity of the world to stop, including any candidate preparing a replacement.
    /// </param>
    /// <returns>
    /// True when no slot remains for this world. False if a transition or frame is in progress.
    /// </returns>
    public async ValueTask<bool> RetireSessionAsync(Guid sessionID)
    {
        if (!await m_changes.WaitAsync(0).ConfigureAwait(false))
        {
            return false;
        }
        try
        {
            ProcessSlot? active = m_active?.identity.sessionID == sessionID ? m_active : null;
            if (active is not null && !active.TryCloseExchanges(expectedVersion: null, sameSession: false, out _))
            {
                return false;
            }
            try
            {
                if (m_secondary?.identity.sessionID == sessionID)
                {
                    await RetireSecondaryAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (active is not null)
                {
                    await RetireActiveAsync(active).ConfigureAwait(false);
                }
            }
            return true;
        }
        finally
        {
            m_changes.Release();
        }
    }

    /// <summary>
    /// Revokes authority and confirms both process slots have exited before releasing their leases.
    /// </summary>
    /// <returns>
    /// A task that completes after both slots have retired.
    /// </returns>
    public async ValueTask DisposeAsync()
    {
        m_closing = true;
        await m_changes.WaitAsync().ConfigureAwait(false);
        try
        {
            try
            {
                try
                {
                    await RetireSecondaryAsync().ConfigureAwait(false);
                }
                finally
                {
                    await RetireStandbyAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (m_active is { } active)
                {
                    await RetireActiveAsync(active).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            m_changes.Release();
        }
    }

    internal async Task<ScriptExecutionSceneSet?> CaptureRecoveryAsync(ScriptExecutionIdentity identity)
        => (await ExchangeWorldAsync(identity, ScriptExecutionWorldCommand.CaptureRecovery).ConfigureAwait(false)).checkpoint?.sceneSet;

    internal ScriptExecutionArtifacts RetainDeployment(ScriptExecutionIdentity identity)
    {
        if (Volatile.Read(ref m_active) is not { } active || active.identity != identity
            || active.artifactLease is not ScriptExecutionArtifacts artifacts
        ) {
            throw new InvalidOperationException("The published deployment is no longer available.");
        }
        return artifacts.Retain();
    }

    internal async ValueTask<ScriptExecutionHierarchy> ReadPreparedHierarchyAsync(
        ScriptExecutionIdentity candidate,
        CancellationToken cancellationToken
    ) {
        await m_changes.WaitAsync().ConfigureAwait(false);
        try
        {
            if (m_closing || !m_candidateReady || m_secondary is not { } slot || slot.identity != candidate)
            {
                throw new InvalidOperationException("The prepared generation cannot supply a hierarchy baseline.");
            }
            using CancellationTokenSource read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            read.CancelAfter(FRAME_TIMEOUT);
            try
            {
                return await m_frames.ReadHierarchyAsync(slot.channel!, candidate, baseline: null, read.Token).ConfigureAwait(false)
                       ?? throw new InvalidDataException(
                           slot.channel!.snapshotRejection ?? "The prepared generation could not project its hierarchy."
                       );
            }
            catch (Exception projectionFailure)
            {
                try
                {
                    await RetireSecondaryAsync().ConfigureAwait(false);
                }
                catch (Exception retirementFailure)
                {
                    throw new AggregateException(projectionFailure, retirementFailure);
                }
                throw;
            }
        }
        finally
        {
            m_changes.Release();
        }
    }

    internal bool TryPublishWithRetirement(
        ScriptExecutionIdentity candidate,
        ScriptExecutionIdentity? expectedActive,
        out Task retirement,
        out bool requiresRefresh
    ) {
        retirement = Task.CompletedTask;
        requiresRefresh = false;
        if (!m_changes.Wait(0))
        {
            return false;
        }
        try
        {
            if (m_closing || !m_candidateReady || m_secondary is not { } next || next.identity != candidate
                || m_active?.identity != expectedActive || next.process.hasExited
                || next.checkpointSource is { } source && m_active?.captureSource != source
            ) {
                return false;
            }
            if (m_active is { } active
                && !active.TryCloseExchanges(
                    next.sourceVersion,
                    active.identity.sessionID == candidate.sessionID,
                    out requiresRefresh
                )
            ) {
                return false;
            }
            // Publication ends the candidate restore stream. Live capture starts with a full checkpoint.
            next.journal = new ScriptExecutionSceneJournal();
            m_secondary = m_active;
            Volatile.Write(ref m_active, next);
            m_published = candidate;
            m_candidateReady = false;
            if (m_secondary is { } previous)
            {
                m_secondaryRetirement = JobResourceManager.instance.RunShutdownAsync(() => RetireSlotAsync(previous));
                retirement = m_secondaryRetirement;
            }
            return true;
        }
        finally
        {
            m_changes.Release();
        }
    }

    internal async Task<ScriptExecutionReceipt> ControlAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionOperation operation,
        int frames = 0,
        ReadOnlyMemory<byte> input = default,
        ScriptExecutionViewports viewports = default,
        ScriptExecutionSceneNavigation sceneNavigation = default
    ) {
        WorldReply reply = await ExchangeWorldAsync(
            identity,
            ScriptExecutionWorldCommand.Control,
            input: input,
            operation: operation,
            frames: frames,
            viewports: viewports,
            sceneNavigation: sceneNavigation
        ).ConfigureAwait(false);
        return reply.receipt ?? throw new InvalidOperationException("The published generation rejected the Play barrier.");
    }

    internal async Task<ScriptExecutionSceneSet?> ReceiveRecoveryAsync(
        ScriptExecutionIdentity identity,
        Task<ScriptExecutionReceipt> sample
    ) {
        ScriptExecutionReceipt receipt = await sample.ConfigureAwait(false);
        if (Volatile.Read(ref m_active) is not { } active || active.identity != identity)
        {
            return null;
        }
        using var timeout = new CancellationTokenSource(FRAME_TIMEOUT);
        ScriptExecutionChannel recovery = active.process.recovery;
        try
        {
            ScriptExecutionSceneSet? snapshot = await m_frames.ReceiveCaptureAsync(recovery, active.recoveryJournal, true, timeout.Token)
                .ConfigureAwait(false);
            if (snapshot is not null && snapshot.capturedState?.frameCount != receipt.frame)
            {
                throw new InvalidDataException("Recovery does not match the sampled frame.");
            }
            active.checkpointWarning = recovery.snapshotRejection;
            return snapshot;
        }
        catch (Exception failure)
        {
            // A broken stream cannot be reused. Retire only the generation that issued this sample.
            m_lastFailure = (identity, $"Recovery transfer failed. {failure.Message}");
            await RetireFailedAsync(active, failure).ConfigureAwait(false);
            throw;
        }
    }

    internal async ValueTask<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> ExchangeSceneEditAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneEdit request,
        CancellationToken cancellationToken
    ) {
        byte[] bytes = await JobResourceManager.instance.RunAsync(() =>
        {
            byte[] payload = request.Encode();
            ArgumentOutOfRangeException.ThrowIfGreaterThan(payload.Length, ScriptExecutionFrame.SCENE_EDIT_BYTES_LIMIT);
            _ = ScriptExecutionSceneEdit.Decode(payload);
            return payload;
        }).ConfigureAwait(false);
        (ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged) = await ReadReceiptAsync(
            request,
            bytes,
            cancellationToken
        ).ConfigureAwait(false);
        if (receipt.state != ScriptExecutionSceneEditState.OutcomeUnknown || request.operation == ScriptExecutionSceneEditOperation.Lookup)
        {
            return (receipt, mayHaveChanged);
        }
        var lookup = new ScriptExecutionSceneEdit(request.requestID, 0, ScriptExecutionSceneEditOperation.Lookup, [], []);
        (ScriptExecutionSceneEditReceipt recovered, _) = await ReadReceiptAsync(
            lookup,
            lookup.Encode(),
            CancellationToken.None
        ).ConfigureAwait(false);
        return (recovered, mayHaveChanged);

        async ValueTask<(ScriptExecutionSceneEditReceipt receipt, bool mayHaveChanged)> ReadReceiptAsync(
            ScriptExecutionSceneEdit message,
            byte[] payload,
            CancellationToken cancellationToken
        ) {
            bool isLookup = message.operation == ScriptExecutionSceneEditOperation.Lookup;
            try
            {
                WorldReply reply = await ExchangeWorldAsync(
                    identity,
                    ScriptExecutionWorldCommand.SceneEdit,
                    input: payload,
                    cancellationToken: cancellationToken
                ).ConfigureAwait(false);
                return reply.sceneEdit is { } response
                       ? (ScriptExecutionSceneEditReceipt.Decode(response.Span, request), reply.sceneEdited)
                       : (new(
                           message.requestID,
                           isLookup ? ScriptExecutionSceneEditState.OutcomeUnknown : ScriptExecutionSceneEditState.TargetUnavailable,
                           []
                       ), false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return (new(message.requestID, ScriptExecutionSceneEditState.Canceled, []), false);
            }
            catch (Exception failure) when (
                failure is IOException or InvalidDataException or System.Text.Json.JsonException or OperationCanceledException
            )
            {
                return (new(message.requestID, ScriptExecutionSceneEditState.OutcomeUnknown, []), !isLookup);
            }
        }
    }

    internal async ValueTask<ScriptExecutionHierarchy?> ReadHierarchyAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionHierarchy? hierarchyBaseline,
        CancellationToken cancellationToken
    ) => (await ExchangeWorldAsync(
        identity,
        ScriptExecutionWorldCommand.ReadHierarchy,
        cancellationToken: cancellationToken,
        hierarchyBaseline: hierarchyBaseline
    ).ConfigureAwait(false)).hierarchy;

    internal async Task<ScriptExecutionSceneHit?> PickSceneAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionScenePick pick
    ) => (await ExchangeWorldAsync(
        identity,
        ScriptExecutionWorldCommand.PickScene,
        input: m_frames.CreatePickRequest(pick)
    ).ConfigureAwait(false)).picked;

    internal async ValueTask<ScriptExecutionInspection?> ReadSceneInspectionAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget target
    ) => (await ExchangeWorldAsync(
        identity,
        ScriptExecutionWorldCommand.ReadSceneInspection,
        inspectionTarget: target
    ).ConfigureAwait(false)).sceneInspection;

    internal async ValueTask<string?> ReadPageAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionPage page,
        int offset,
        int count,
        Guid previewID = default
    ) => (await ExchangeWorldAsync(
        identity,
        ScriptExecutionWorldCommand.ReadPage,
        input: m_frames.CreatePageRequest(page, offset, count),
        previewID: previewID
    ).ConfigureAwait(false)).json;

    internal async ValueTask<string?> ReadPropertyAsync(
        ScriptExecutionIdentity identity,
        Guid target,
        string name,
        Guid previewID = default
    ) {
        byte[] request = m_frames.CreatePropertyRequest(target, name);
        return (await ExchangeWorldAsync(
            identity,
            ScriptExecutionWorldCommand.ReadProperty,
            input: request,
            previewID: previewID
        ).ConfigureAwait(false)).json;
    }

    internal async ValueTask<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)> RenderDocumentAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionDocument document
    ) {
        WorldReply reply = await ExchangeWorldAsync(
            identity,
            ScriptExecutionWorldCommand.RenderDocument,
            document: document
        ).ConfigureAwait(false);
        if (!reply.admitted)
        {
            throw new InvalidOperationException("The document generation is no longer available.");
        }
        return (reply.metadata, reply.output);
    }

    internal async ValueTask<ScriptExecutionRenderedFrame?> RenderPreviewAsync(
        ScriptExecutionIdentity identity,
        Guid previewID,
        (int width, int height) size,
        CancellationToken cancellationToken
    ) {
        WorldReply reply = await ExchangeWorldAsync(
            identity,
            ScriptExecutionWorldCommand.RenderPreview,
            size: size,
            previewID: previewID,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        if (!reply.admitted)
        {
            throw new InvalidOperationException("The preview generation is no longer available.");
        }
        return reply.output;
    }

    internal async ValueTask<ScriptExecutionSceneSet?> CapturePreviewAsync(
        ScriptExecutionIdentity identity,
        Guid previewID
    ) => (await ExchangeWorldAsync(identity, ScriptExecutionWorldCommand.Capture, previewID: previewID)
        .ConfigureAwait(false)).scenes;

    internal async ValueTask<ScriptExecutionWorldState?> ExchangePreviewAsync(
        ScriptExecutionIdentity identity,
        Guid previewID,
        ScriptExecutionWorldCommand command,
        ScriptExecutionPreviewStart? start = null
    ) {
        WorldReply reply = await ExchangeWorldAsync(
            identity,
            command,
            previewID: previewID,
            start: start
        ).ConfigureAwait(false);
        if (!reply.admitted && (command != ScriptExecutionWorldCommand.ClosePreview || HasAuthority(identity)))
        {
            throw new InvalidOperationException("The preview generation is no longer available.");
        }
        return reply.state;
    }

    internal async ValueTask<(
        bool admitted,
        bool changed,
        ScriptExecutionRenderedFrame? output,
        ScriptExecutionTextInput? textInput
    )> AdvanceCoreAsync(
        ScriptExecutionIdentity identity,
        float deltaTime,
        (int width, int height)? outputSize,
        ReadOnlyMemory<byte> input,
        Guid previewID,
        CancellationToken cancellationToken
    ) {
        if (outputSize is { } size
            && (size.width <= 0 || size.height <= 0 || size.width > ScriptExecutionRenderedFrame.PIXEL_BYTES_LIMIT / 4 / size.height)
        ) {
            throw new ArgumentOutOfRangeException(nameof(outputSize));
        }
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        if (input.Length > ScriptExecutionFrame.INPUT_BYTES_LIMIT)
        {
            throw new ArgumentOutOfRangeException(nameof(input));
        }
        WorldReply reply = await ExchangeWorldAsync(
            identity,
            outputSize.HasValue ? ScriptExecutionWorldCommand.AdvanceWithOutput : ScriptExecutionWorldCommand.Advance,
            deltaTime,
            outputSize.GetValueOrDefault(),
            input,
            previewID: previewID,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        return (reply.admitted, reply.changed, reply.output, reply.textInput);
    }

    internal (string? hierarchy, string? checkpoint) GetSnapshotWarnings(ScriptExecutionIdentity identity)
        => Volatile.Read(ref m_active) is { } active && active.identity == identity
           ? (active.hierarchyWarning, active.checkpointWarning)
           : default;

    internal string FailureReason(ScriptExecutionIdentity identity)
        => m_lastFailure is { } last && last.id == identity ? last.reason : "The execution worker exited.";

    private bool IsStale(ScriptExecutionIdentity identity)
        => m_published is { } published
           && published.sessionID == identity.sessionID
           && published.generation >= identity.generation;

    private ValueTask<bool> StageCompilationCoreAsync(
        ScriptExecutionIdentity identity,
        string projectDirectory,
        ScriptCompilationResult compilation,
        ScriptExecutionSceneSet? sceneSet,
        ScriptExecutionCheckpoint? checkpoint,
        string? contentPackPath,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(compilation);
        var artifacts = new ScriptExecutionArtifacts(projectDirectory, compilation);
        return StageCoreAsync(identity, artifacts, PrepareAsync, checkpoint, cancellationToken);

        async Task PrepareAsync(
            ScriptExecutionChannel channel,
            CancellationToken cancellationToken
        ) {
            await artifacts.PrepareAsync(compilation, contentPackPath, channel, cancellationToken).ConfigureAwait(false);
            if (sceneSet is not null)
            {
                await sceneSet.RestoreAsync(channel, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask<bool> StageCoreAsync(
        ScriptExecutionIdentity identity,
        IDisposable artifactLease,
        Func<ScriptExecutionChannel, CancellationToken, Task> prepare,
        ScriptExecutionCheckpoint? checkpoint,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(artifactLease);
        bool leaseOwnsSlot = false;
        IDisposable? claim = null;
        try
        {
            ArgumentNullException.ThrowIfNull(prepare);
            if (identity.productBuildID != m_productBuildID || identity.sessionID == Guid.Empty || identity.generation <= 0)
            {
                throw new ArgumentException("The candidate does not belong to the installed Editor build.", nameof(identity));
            }
            if (!await m_changes.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
            try
            {
                ObjectDisposedException.ThrowIf(m_closing, this);
                if (m_candidateReady || IsStale(identity)
                    || checkpoint is not null
                       && (m_active?.captureSource != checkpoint.source || checkpoint.identity.sessionID != identity.sessionID)
                ) {
                    return false;
                }
                await RetireSecondaryAsync().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                using CancellationTokenSource preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                preparation.CancelAfter(PREPARATION_TIMEOUT);
                ScriptExecutionProcess? process = null;
                if (TakeStandby() is { } standby)
                {
                    if (standby.process.hasExited)
                    {
                        await ReleaseStandbyAsync(standby).ConfigureAwait(false);
                    }
                    else
                    {
                        (process, claim) = standby;
                    }
                }
                if (process is null)
                {
                    claim = await m_workerBudget.ReserveExecutionAsync(preparation.Token).ConfigureAwait(false);
                    preparation.Token.ThrowIfCancellationRequested();
                    process = ScriptExecutionProcess.Start(m_launch(), m_workerBudget.admissionGroup);
                }
                var slot = new ProcessSlot(identity, process, artifactLease, claim!)
                {
                    checkpointSource = checkpoint?.source,
                    sourceVersion = checkpoint?.version
                };
                m_secondary = slot;
                leaseOwnsSlot = true;
                try
                {
                    ScriptExecutionChannel channel = await slot.process
                        .ConnectAsync(identity, m_receivePresentation, m_retirePresentation, preparation.Token)
                        .ConfigureAwait(false);
                    await prepare(channel, preparation.Token).ConfigureAwait(false);
                    if (checkpoint is not null)
                    {
                        await checkpoint.sceneSet.RestoreAsync(channel, slot.journal, preparation.Token).ConfigureAwait(false);
                    }
                    preparation.Token.ThrowIfCancellationRequested();
                    if (slot.process.hasExited)
                    {
                        throw new IOException("The script execution worker exited during preparation.");
                    }
                    slot.channel = channel;
                    m_candidateReady = true;
                    return true;
                }
                catch (Exception preparationFailure)
                {
                    try
                    {
                        await RetireSecondaryAsync().ConfigureAwait(false);
                    }
                    catch (Exception retirementFailure)
                    {
                        throw new AggregateException(preparationFailure, retirementFailure);
                    }
                    throw;
                }
            }
            finally
            {
                m_changes.Release();
            }
        }
        finally
        {
            if (!leaseOwnsSlot)
            {
                claim?.Dispose();
                artifactLease.Dispose();
            }
        }
    }

    private async ValueTask<WorldReply> ExchangeWorldAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionWorldCommand command,
        float deltaTime = 0,
        (int width, int height) size = default,
        ReadOnlyMemory<byte> input = default,
        Guid previewID = default,
        ScriptExecutionPreviewStart? start = null,
        ScriptExecutionOperation operation = default,
        int frames = 0,
        ScriptExecutionSceneTarget inspectionTarget = default,
        ScriptExecutionViewports viewports = default,
        ScriptExecutionSceneNavigation sceneNavigation = default,
        ScriptExecutionHierarchy? hierarchyBaseline = null,
        ScriptExecutionDocument? document = null,
        CancellationToken cancellationToken = default
    ) {
        // An Editor sample may still be in flight when a Preview, Inspector or CLI barrier arrives.
        // Preserve the explicit frame API's single-admission contract.
        bool manual = previewID == Guid.Empty
                      && command is ScriptExecutionWorldCommand.Advance or ScriptExecutionWorldCommand.AdvanceWithOutput;
        if (!await m_commands.WaitAsync(manual ? 0 : Timeout.Infinite, cancellationToken).ConfigureAwait(false))
        {
            return default;
        }
        try
        {
            return await ExchangeSingleAsync(
                identity,
                command,
                deltaTime,
                size,
                input,
                previewID,
                start,
                operation,
                frames,
                inspectionTarget,
                viewports,
                sceneNavigation,
                hierarchyBaseline,
                document,
                cancellationToken
            ).ConfigureAwait(false);
        }
        finally
        {
            m_commands.Release();
        }
    }

    private async ValueTask<WorldReply> ExchangeSingleAsync(
        ScriptExecutionIdentity identity,
        ScriptExecutionWorldCommand command,
        float deltaTime,
        (int width, int height) size,
        ReadOnlyMemory<byte> input,
        Guid previewID,
        ScriptExecutionPreviewStart? start,
        ScriptExecutionOperation operation,
        int frames,
        ScriptExecutionSceneTarget inspectionTarget,
        ScriptExecutionViewports viewports,
        ScriptExecutionSceneNavigation sceneNavigation,
        ScriptExecutionHierarchy? hierarchyBaseline,
        ScriptExecutionDocument? document,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource exchange = command is ScriptExecutionWorldCommand.SceneEdit
                                                 or ScriptExecutionWorldCommand.ReadHierarchy
                                                 ? new CancellationTokenSource()
                                                 : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (m_closing || Volatile.Read(ref m_active) is not { } active || active.identity != identity
            || active.process.hasExited || !active.TryBeginExchange()
        ) {
            return default;
        }
        try
        {
            exchange.CancelAfter(frames > 1 ? PREPARATION_TIMEOUT : FRAME_TIMEOUT);
            ScriptExecutionReceipt? receipt = null;
            bool changed = false;
            ScriptExecutionTextInput? textInput = null;
            ScriptExecutionSceneSet? captured = null;
            ScriptExecutionWorldState? state = null;
            ScriptExecutionRenderedFrame? output = null;
            ReadOnlyMemory<byte> metadata = default;
            string? json = null;
            ReadOnlyMemory<byte>? audition = null;
            ReadOnlyMemory<byte>? sceneEdit = null;
            ScriptExecutionHierarchy? hierarchy = null;
            ScriptExecutionSceneHit? picked = null;
            ScriptExecutionInspection? sceneInspection = null;
            bool sceneEdited = false;
            if (previewID != Guid.Empty
                && command is not (ScriptExecutionWorldCommand.OpenPreview or ScriptExecutionWorldCommand.ClosePreview)
            ) {
                await m_frames.AddressPreviewAsync(active.channel!, previewID, exchange.Token).ConfigureAwait(false);
            }
            switch (command)
            {
                case ScriptExecutionWorldCommand.AuditionAudio:
                    audition = await m_frames.ExchangeAudioAsync(active.channel!, input, exchange.Token).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.Control:
                    receipt = await active.control.ExchangeAsync(
                        active.channel!,
                        operation,
                        frames,
                        input,
                        viewports,
                        sceneNavigation,
                        exchange.Token
                    ).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.RenderDocument:
                    (metadata, output) = await m_frames.RenderDocumentAsync(active.channel!, identity, document!, exchange.Token)
                        .ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.RenderPreview:
                    output = await m_frames.RenderPreviewAsync(active.channel!, identity, size, exchange.Token).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.OpenPreview:
                    state = await m_frames.OpenPreviewAsync(active.channel!, previewID, start!, exchange.Token)
                        .ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.ClosePreview:
                    await m_frames.ClosePreviewAsync(active.channel!, previewID, exchange.Token).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.Advance:
                    (changed, textInput) = await m_frames.AdvanceAsync(
                        active.channel!,
                        deltaTime,
                        input,
                        exchange.Token
                    ).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.AdvanceWithOutput:
                    (changed, output, textInput) = await m_frames.AdvanceWithOutputAsync(
                        active.channel!,
                        identity,
                        deltaTime,
                        size,
                        input,
                        exchange.Token
                    ).ConfigureAwait(false);
                    if (output is not null)
                    {
                        active.AcceptOutput(output.frameNumber);
                    }
                    break;
                case ScriptExecutionWorldCommand.CaptureRecovery:
                case ScriptExecutionWorldCommand.Capture:
                    captured = await m_frames.CaptureAsync(
                        active.channel!,
                        previewID == Guid.Empty ? active.journal : null,
                        command == ScriptExecutionWorldCommand.CaptureRecovery,
                        exchange.Token
                    ).ConfigureAwait(false);
                    if (previewID == Guid.Empty)
                    {
                        active.checkpointWarning = active.channel!.snapshotRejection;
                    }
                    break;
                case ScriptExecutionWorldCommand.ReadState:
                    state = await m_frames.ReadStateAsync(active.channel!, exchange.Token).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.SceneEdit:
                {
                    (sceneEdit, sceneEdited) = await m_frames.ExchangeSceneEditAsync(
                        active.channel!,
                        input,
                        active.control,
                        exchange.Token
                    ).ConfigureAwait(false);
                    break;
                }
                case ScriptExecutionWorldCommand.ReadHierarchy:
                    hierarchy = await m_frames.ReadHierarchyAsync(active.channel!, identity, hierarchyBaseline, exchange.Token)
                        .ConfigureAwait(false);
                    active.hierarchyWarning = active.channel!.snapshotRejection;
                    break;
                case ScriptExecutionWorldCommand.PickScene:
                    picked = await m_frames.PickSceneAsync(active.channel!, input, exchange.Token).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.ReadSceneInspection:
                    sceneInspection = await m_frames.ReadSceneInspectionAsync(
                        active.channel!,
                        identity,
                        inspectionTarget,
                        exchange.Token
                    ).ConfigureAwait(false);
                    break;
                case ScriptExecutionWorldCommand.ReadPage:
                case ScriptExecutionWorldCommand.ReadProperty:
                    json = await m_frames.ReadJsonAsync(active.channel!, input, exchange.Token).ConfigureAwait(false);
                    break;
                default:
                    throw new InvalidOperationException("The world operation requires a published execution worker.");
            }
            long version = active.EndExchange(
                failed: false,
                edited: sceneEdited,
                control: receipt is null ? null : operation,
                advanced: previewID == Guid.Empty
                          && command is ScriptExecutionWorldCommand.Advance or ScriptExecutionWorldCommand.AdvanceWithOutput
            );
            ScriptExecutionCheckpoint? checkpoint = captured is not null && previewID == Guid.Empty
                                                    ? new ScriptExecutionCheckpoint(active.captureSource, identity, version, captured)
                                                    : null;
            return new WorldReply(
                true,
                checkpoint,
                captured,
                state,
                output,
                json,
                audition,
                sceneEdit,
                sceneEdited,
                changed,
                textInput,
                receipt,
                hierarchy,
                sceneInspection,
                picked,
                metadata
            );
        }
        catch (Exception exchangeFailure)
        {
            string reason = exchangeFailure is OperationCanceledException && !cancellationToken.IsCancellationRequested
                            ? "Worker exchange timed out."
                            : exchangeFailure.Message;
            m_lastFailure = (identity, $"{command} {operation}: {reason}");
            _ = active.EndExchange(failed: true, advanced: false);
            await RetireFailedAsync(active, exchangeFailure).ConfigureAwait(false);
            if (command == ScriptExecutionWorldCommand.SceneEdit && exchangeFailure is OperationCanceledException)
            {
                throw new IOException("The admitted scene edit did not finish before the exchange deadline.", exchangeFailure);
            }
            throw;
        }
    }

    private async Task RetireFailedAsync(
        ProcessSlot active,
        Exception failure
    ) {
        await m_changes.WaitAsync().ConfigureAwait(false);
        try
        {
            if (m_active == active)
            {
                await RetireActiveAsync(active).ConfigureAwait(false);
            }
        }
        catch (Exception retirementFailure)
        {
            throw new AggregateException(failure, retirementFailure);
        }
        finally
        {
            m_changes.Release();
        }
    }

    private async Task RetireActiveAsync(ProcessSlot active)
    {
        await RetireSlotAsync(active).ConfigureAwait(false);
        Volatile.Write(ref m_active, null);
    }

    private async Task RetireStandbyAsync()
    {
        if (TakeStandby() is { } standby)
        {
            await ReleaseStandbyAsync(standby).ConfigureAwait(false);
        }
    }

    private (ScriptExecutionProcess process, IDisposable claim)? TakeStandby()
    {
        lock (m_standbySync)
        {
            (ScriptExecutionProcess process, IDisposable claim)? standby = m_standby;
            m_standby = null;
            return standby;
        }
    }

    private async Task RetireSecondaryAsync()
    {
        m_candidateReady = false;
        if (m_secondary is { } secondary)
        {
            try
            {
                await (m_secondaryRetirement ?? RetireSlotAsync(secondary)).ConfigureAwait(false);
                m_secondary = null;
            }
            finally
            {
                m_secondaryRetirement = null;
            }
        }
    }

    private static async Task ReleaseStandbyAsync((ScriptExecutionProcess process, IDisposable claim) standby)
    {
        try
        {
            await standby.process.RetireAsync().ConfigureAwait(false);
        }
        finally
        {
            standby.claim.Dispose();
        }
    }

    private static async Task RetireSlotAsync(ProcessSlot slot)
    {
        await slot.process.RetireAsync().ConfigureAwait(false);
        slot.claim.Dispose();
        slot.artifactLease.Dispose();
    }

    private readonly record struct WorldReply(
        bool admitted,
        ScriptExecutionCheckpoint? checkpoint,
        ScriptExecutionSceneSet? scenes,
        ScriptExecutionWorldState? state,
        ScriptExecutionRenderedFrame? output,
        string? json,
        ReadOnlyMemory<byte>? audition,
        ReadOnlyMemory<byte>? sceneEdit,
        bool sceneEdited,
        bool changed,
        ScriptExecutionTextInput? textInput,
        ScriptExecutionReceipt? receipt,
        ScriptExecutionHierarchy? hierarchy,
        ScriptExecutionInspection? sceneInspection,
        ScriptExecutionSceneHit? picked,
        ReadOnlyMemory<byte> metadata
    );

    private sealed class ProcessSlot(
        ScriptExecutionIdentity identity,
        ScriptExecutionProcess process,
        IDisposable artifactLease,
        IDisposable claim
    ) {
        private readonly object m_exchanges = new();
        private bool m_exchangeInFlight;
        private volatile bool m_exchangesClosed;
        private volatile bool m_faulted;
        private bool m_running;
        private long m_frame;
        private long m_version;
        private long m_outputFrame;

        internal ScriptExecutionControl control { get; } = new(identity);

        internal ScriptExecutionIdentity identity { get; } = identity;

        internal ScriptExecutionProcess process { get; } = process;

        internal IDisposable artifactLease { get; } = artifactLease;

        internal IDisposable claim { get; } = claim;

        internal object captureSource { get; } = new();

        internal ScriptExecutionSceneJournal journal { get; set; } = new();
        internal ScriptExecutionSceneJournal recoveryJournal { get; } = new();

        internal object? checkpointSource { get; set; }

        internal long? sourceVersion { get; set; }

        internal ScriptExecutionChannel? channel { get; set; }

        internal string? hierarchyWarning { get; set; }
        internal string? checkpointWarning { get; set; }

        internal bool acceptsExchanges => !m_exchangesClosed && !m_faulted;

        internal void AcceptOutput(long frame)
        {
            if (frame <= m_outputFrame || frame > m_frame + 1)
            {
                throw new InvalidDataException("The script execution image does not identify a new admitted frame.");
            }
            m_outputFrame = frame;
        }

        internal bool TryBeginExchange()
        {
            lock (m_exchanges)
            {
                if (m_exchangesClosed || m_exchangeInFlight || m_faulted)
                {
                    return false;
                }
                m_exchangeInFlight = true;
                return true;
            }
        }

        internal bool TryCloseExchanges(
            long? expectedVersion,
            bool sameSession,
            out bool requiresRefresh
        ) {
            lock (m_exchanges)
            {
                requiresRefresh = false;
                if (m_exchangeInFlight || sameSession && m_running && !process.hasExited
                    || expectedVersion.HasValue && (m_faulted || process.hasExited)
                ) {
                    return false;
                }
                // Only a live, quiescent source can issue a replacement for a stale checkpoint.
                if (expectedVersion is long version && m_version != version)
                {
                    requiresRefresh = true;
                    return false;
                }
                if (sameSession && expectedVersion is null && m_version != 0 && !m_faulted && !process.hasExited)
                {
                    return false;
                }
                m_exchangesClosed = true;
                return true;
            }
        }

        internal long EndExchange(
            bool failed,
            bool advanced,
            bool edited = false,
            ScriptExecutionOperation? control = null
        ) {
            lock (m_exchanges)
            {
                if (advanced)
                {
                    m_frame++;
                }
                if (control is ScriptExecutionOperation.Resume or ScriptExecutionOperation.Pause)
                {
                    m_running = control == ScriptExecutionOperation.Resume;
                }
                if (advanced || edited || control.HasValue)
                {
                    m_version++;
                }
                m_faulted = failed;
                m_exchangeInFlight = false;
                return m_version;
            }
        }
    }
}
