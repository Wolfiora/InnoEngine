using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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

    private readonly Func<ProcessStartInfo> m_launch;
    private readonly SemaphoreSlim m_changes = new(1, 1);
    private readonly Guid m_productBuildID;
    private ProcessSlot? m_active;
    private ProcessSlot? m_secondary;
    private ScriptExecutionIdentity? m_published;
    private bool m_candidateReady;
    private volatile bool m_closing;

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
    ) {
        ArgumentNullException.ThrowIfNull(launch);
        m_productBuildID = productBuildID;
        m_launch = launch;
    }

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
    public async ValueTask<bool> StageAsync(
        ScriptExecutionIdentity identity,
        IDisposable artifactLease,
        Func<ScriptExecutionChannel, CancellationToken, Task> prepare,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(artifactLease);
        bool leaseOwnsSlot = false;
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
                if (m_secondary is not null || IsStale(identity))
                {
                    return false;
                }
                using CancellationTokenSource preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                preparation.CancelAfter(PREPARATION_TIMEOUT);
                var slot = new ProcessSlot(identity, ScriptExecutionProcess.Start(m_launch()), artifactLease);
                m_secondary = slot;
                leaseOwnsSlot = true;
                try
                {
                    ScriptExecutionChannel channel = await slot.process.ConnectAsync(identity, preparation.Token).ConfigureAwait(false);
                    await prepare(channel, preparation.Token).ConfigureAwait(false);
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
                artifactLease.Dispose();
            }
        }
    }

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
        ArgumentNullException.ThrowIfNull(compilation);
        ArgumentNullException.ThrowIfNull(sceneSet);
        var artifacts = new ScriptExecutionArtifacts(projectDirectory);
        return StageAsync(
            identity,
            artifacts,
            async (
                channel,
                cancellationToken
            ) =>
            {
                await artifacts.PrepareAsync(compilation, contentPackPath, channel, cancellationToken).ConfigureAwait(false);
                await sceneSet.RestoreAsync(channel, cancellationToken).ConfigureAwait(false);
            },
            cancellationToken
        );
    }

    /// <summary>
    /// Publishes the prepared candidate at the caller's owner-thread safe point.
    /// The replaced process loses authority synchronously and occupies the retirement slot.
    /// </summary>
    /// <param name="candidate">
    /// The exact candidate accepted by the owner for publication.
    /// </param>
    /// <param name="expectedActive">
    /// The active generation that the owner prepared to replace, or null for initial publication.
    /// </param>
    /// <returns>
    /// True if authority transferred. A busy supervisor, stale expectation or exited candidate returns false.
    /// </returns>
    public bool TryPublish(
        ScriptExecutionIdentity candidate,
        ScriptExecutionIdentity? expectedActive
    ) {
        if (!m_changes.Wait(0))
        {
            return false;
        }
        try
        {
            if (m_closing || !m_candidateReady || m_secondary is not { } next || next.identity != candidate
                || m_active?.identity != expectedActive || next.process.hasExited
            ) {
                return false;
            }
            if (m_active is { } active && !active.TryStopFrames())
            {
                return false;
            }
            m_secondary = m_active;
            Volatile.Write(ref m_active, next);
            m_published = candidate;
            m_candidateReady = false;
            return true;
        }
        finally
        {
            m_changes.Release();
        }
    }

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
           && !active.isFaulted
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
    /// <param name="cancellationToken">
    /// Cancels the frame. A failed exchange revokes the worker's authority and begins retirement.
    /// </param>
    /// <returns>
    /// True once the frame completes, or false when the generation is unavailable or already advancing a frame.
    /// </returns>
    public async ValueTask<bool> AdvanceFrameAsync(
        ScriptExecutionIdentity identity,
        float deltaTime,
        CancellationToken cancellationToken = default
    ) {
        if (!float.IsFinite(deltaTime) || deltaTime < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(deltaTime));
        }
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource frame = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        frame.CancelAfter(FRAME_TIMEOUT);
        if (m_closing || Volatile.Read(ref m_active) is not { } active || active.identity != identity
            || active.process.hasExited || !active.TryBeginFrame()
        ) {
            return false;
        }

        try
        {
            await ScriptExecutionFrame.AdvanceAsync(active.channel!, deltaTime, frame.Token).ConfigureAwait(false);
            active.EndFrame(failed: false);
            return true;
        }
        catch (Exception frameFailure)
        {
            active.EndFrame(failed: true);
            try
            {
                await m_changes.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (m_active == active)
                    {
                        await RetireActiveAsync(active).ConfigureAwait(false);
                    }
                }
                finally
                {
                    m_changes.Release();
                }
            }
            catch (Exception retirementFailure)
            {
                throw new AggregateException(frameFailure, retirementFailure);
            }
            throw;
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
                await RetireSecondaryAsync().ConfigureAwait(false);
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

    private bool IsStale(ScriptExecutionIdentity identity)
        => m_published is { } published
           && published.sessionID == identity.sessionID
           && published.generation >= identity.generation;

    private async Task RetireActiveAsync(ProcessSlot active)
    {
        await active.process.RetireAsync().ConfigureAwait(false);
        Volatile.Write(ref m_active, null);
        active.artifactLease.Dispose();
    }

    private async Task RetireSecondaryAsync()
    {
        m_candidateReady = false;
        if (m_secondary is { } secondary)
        {
            await secondary.process.RetireAsync().ConfigureAwait(false);
            m_secondary = null;
            secondary.artifactLease.Dispose();
        }
    }

    private sealed class ProcessSlot(
        ScriptExecutionIdentity identity,
        ScriptExecutionProcess process,
        IDisposable artifactLease
    ) {
        private readonly object m_frames = new();
        private bool m_frameInFlight;
        private bool m_framesClosed;
        private volatile bool m_faulted;

        internal ScriptExecutionIdentity identity { get; } = identity;

        internal ScriptExecutionProcess process { get; } = process;

        internal IDisposable artifactLease { get; } = artifactLease;

        internal ScriptExecutionChannel? channel { get; set; }

        internal bool isFaulted => m_faulted;

        internal bool TryBeginFrame()
        {
            lock (m_frames)
            {
                if (m_framesClosed || m_frameInFlight || m_faulted)
                {
                    return false;
                }
                m_frameInFlight = true;
                return true;
            }
        }

        internal bool TryStopFrames()
        {
            lock (m_frames)
            {
                if (m_frameInFlight)
                {
                    return false;
                }
                m_framesClosed = true;
                return true;
            }
        }

        internal void EndFrame(bool failed)
        {
            lock (m_frames)
            {
                m_faulted = failed;
                m_frameInFlight = false;
            }
        }
    }
}
