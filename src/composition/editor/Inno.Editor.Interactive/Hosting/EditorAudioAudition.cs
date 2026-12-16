using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Core.Execution;
using Inno.Core.Jobs;
using Inno.Editor.Audio;
using Inno.Editor.Project;
using Inno.Editor.ScriptExecution;
using Inno.Scripting.Compiler;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactive;

internal sealed class EditorAudioAudition(
    EditorProject project,
    AssetPipeline assets,
    ScriptExecutionSupervisor execution,
    Func<ScriptCompilationResult?> compilation
) : IEditorAudioAudition
{
    private readonly ScriptExecutionSupervisor m_worker = execution.CreateAuditionOwner();
    private readonly EditorAuditionState m_codec = new();
    private ScriptExecutionIdentity? m_identity;
    private ScriptCompilationResult? m_compilation;
    private CancellationTokenSource? m_cancellation;
    private Task<bool>? m_preparation;
    private Task<ReadOnlyMemory<byte>?>? m_exchange;
    private Task? m_retirement;
    private Task? m_disposal;
    private Request? m_request;
    private Request m_inFlight;
    private Guid m_lease;
    private Guid m_selected;
    private AudioPlaybackState m_state = AudioPlaybackState.Invalid;
    private (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? m_mixer;
    private string? m_failure;
    private bool m_hasMixerRequest;
    private long m_revision;
    private long m_nextPoll;
    private bool m_disposed;

    /// <inheritdoc/>
    public string? mixerStatus
    {
        get
        {
            if (!m_hasMixerRequest) return null;
            if (m_request is { operation: 2 } || m_exchange is not null && m_inFlight.operation == 2)
            {
                return "Preparing saved mixer…";
            }
            return m_failure ?? (m_mixer.HasValue ? "Saved mixer is active in Edit Mode." : null);
        }
    }

    /// <inheritdoc/>
    public string? GetBlocker(Guid asset)
    {
        Update();
        if (m_disposed || compilation() is null)
        {
            return "Preview requires an active script generation.";
        }
        return m_selected == asset ? m_failure : null;
    }

    /// <inheritdoc/>
    public Guid Play(AudioClipAsset clip)
    {
        Update();
        var request = new Request(1, clip.identity.persistentID, Guid.NewGuid());
        return Queue(request) ? request.lease : Guid.Empty;
    }

    /// <inheritdoc/>
    public bool ApplyMixer(AudioMixerAsset mixer)
    {
        Update();
        return Queue(new Request(2, mixer.identity.persistentID, Guid.NewGuid()));
    }

    /// <inheritdoc/>
    public AudioPlaybackState GetState(Guid lease)
    {
        Update();
        return lease != Guid.Empty && lease == m_lease ? m_state : AudioPlaybackState.Invalid;
    }

    /// <inheritdoc/>
    public (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixer()
    {
        Update();
        return m_mixer;
    }

    /// <inheritdoc/>
    public void Stop(Guid lease)
    {
        if (lease != Guid.Empty && lease == m_lease)
        {
            m_lease = Guid.Empty;
            m_request = new Request(3, Guid.Empty, Guid.Empty);
            m_state = AudioPlaybackState.Invalid;
        }
    }

    /// <inheritdoc/>
    public void Update()
    {
        if (m_disposed || !CompleteRetirement() || m_compilation is null)
        {
            return;
        }
        if (!ReferenceEquals(compilation(), m_compilation) || m_revision != assets.revision)
        {
            Revoke();
            return;
        }
        if (m_identity is not { } identity)
        {
            return;
        }
        try
        {
            if (m_preparation is { } preparation)
            {
                if (!preparation.IsCompleted)
                {
                    return;
                }
                m_preparation = null;
                if (!preparation.GetAwaiter().GetResult() || !m_worker.TryPublish(identity, null))
                {
                    Fail("Audio audition worker could not be prepared.");
                    return;
                }
            }
            if (!m_worker.HasAuthority(identity))
            {
                Fail("Audio audition worker is no longer available.");
                return;
            }
            if (m_exchange is { } exchange)
            {
                if (!exchange.IsCompleted)
                {
                    return;
                }
                m_exchange = null;
                if (exchange.GetAwaiter().GetResult() is not { } reply)
                {
                    Fail("Audio audition worker did not respond.");
                    return;
                }
                if (m_inFlight.lease == m_lease && m_request is null)
                {
                    (bool accepted, AudioPlaybackState state,
                        (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses) mixer,
                        string? blocker) = m_codec.Read(reply);
                    m_state = state;
                    m_mixer = mixer;
                    if (!accepted)
                    {
                        m_failure = blocker ?? "Audio audition was rejected. See Diagnostics for details.";
                    }
                }
            }
            long now = Environment.TickCount64;
            if (m_request is null && now < m_nextPoll)
            {
                return;
            }
            m_inFlight = m_request ?? new Request(0, Guid.Empty, m_lease);
            m_request = null;
            m_nextPoll = now + 150;
            var command = new byte[17];
            command[0] = m_inFlight.operation;
            _ = m_inFlight.asset.TryWriteBytes(command.AsSpan(1));
            m_exchange = JobResourceManager.instance.RunIOAsync(() => m_worker.ExchangeAuditionAsync(identity, command).AsTask());
        }
        catch (Exception failure) when (IsAuditionFailure(failure))
        {
            Fail(failure.Message);
        }
    }

    /// <inheritdoc/>
    public void Revoke()
    {
        m_lease = Guid.Empty;
        m_selected = Guid.Empty;
        m_request = null;
        m_failure = null;
        m_state = AudioPlaybackState.Invalid;
        m_mixer = null;
        m_hasMixerRequest = false;
        m_compilation = null;
        if (m_identity is not { } identity)
        {
            return;
        }
        CancellationTokenSource? cancellation = m_cancellation;
        Task? pending = (Task?)m_preparation ?? m_exchange;
        m_retirement = JobResourceManager.instance.RunShutdownAsync(() => RetireAsync(identity, pending, cancellation));
        m_identity = null;
        m_preparation = null;
        m_exchange = null;
        m_cancellation = null;
    }

    /// <inheritdoc/>
    public bool TryQuiesce()
    {
        Revoke();
        return CompleteRetirement();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_disposed = true;
        if (!TryQuiesce())
        {
            throw new RetirementPendingException("The audio audition worker is still retiring.");
        }
        m_disposal ??= JobResourceManager.instance.RunShutdownAsync(() => m_worker.DisposeAsync().AsTask());
        if (!m_disposal.IsCompleted)
        {
            throw new RetirementPendingException("The audio audition owner is still retiring.");
        }
        m_disposal.GetAwaiter().GetResult();
    }

    private bool Queue(Request request)
    {
        if (m_disposed || !CompleteRetirement() || compilation() is not { } current
            || !assets.TryGetInfo(request.asset, out AssetInfo? info) || info is not { status: AssetImportStatus.Imported }
        ) {
            return false;
        }
        m_selected = request.asset;
        m_hasMixerRequest = request.operation == 2;
        m_failure = null;
        m_lease = request.lease;
        m_request = request;
        m_state = request.operation == 1 ? AudioPlaybackState.Preparing : AudioPlaybackState.Invalid;
        if (m_identity is null)
        {
            var identity = new ScriptExecutionIdentity(m_worker.productBuildID, Guid.NewGuid(), 1);
            var scenes = new ScriptExecutionSceneSet(null, []) { audioOnly = true };
            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            string directory = project.projectDirectory;
            m_identity = identity;
            m_cancellation = timeout;
            m_compilation = current;
            m_revision = assets.revision;
            try
            {
                m_preparation = project.UseCommittedRuntimeContentPackAsync(
                    (
                        pack,
                        token
                    ) => JobResourceManager.instance.RunIOAsync(
                        () => m_worker.StageCompilationAsync(identity, directory, current, scenes, pack, token).AsTask(),
                        token
                    ),
                    timeout.Token
                );
            }
            catch (Exception failure) when (IsAuditionFailure(failure))
            {
                Fail(failure.Message);
                return false;
            }
        }
        return true;
    }

    private bool CompleteRetirement()
    {
        if (m_retirement is not { } retirement)
        {
            return true;
        }
        if (!retirement.IsCompleted)
        {
            return false;
        }
        retirement.GetAwaiter().GetResult();
        m_retirement = null;
        return true;
    }

    private async Task RetireAsync(
        ScriptExecutionIdentity identity,
        Task? pending,
        CancellationTokenSource? cancellation
    ) {
        using (cancellation)
        {
            cancellation?.Cancel();
            if (pending is not null)
            {
                try
                {
                    await pending.ConfigureAwait(false);
                }
                catch (Exception failure) when (IsAuditionFailure(failure))
                {
                    // The revoked request has no recipient. The worker still has to retire.
                }
            }
        }
        if (!await m_worker.RetireSessionAsync(identity.sessionID).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Could not retire the audio audition worker.");
        }
    }

    private void Fail(string failure)
    {
        Guid selected = m_selected;
        bool mixer = m_hasMixerRequest;
        // A failed worker has no identity left, but its message still belongs to one compilation.
        ScriptCompilationResult? failedCompilation = m_compilation;
        Revoke();
        m_compilation = failedCompilation;
        m_selected = selected;
        m_hasMixerRequest = mixer;
        m_failure = failure;
    }

    private static bool IsAuditionFailure(Exception failure)
        => failure is InvalidOperationException or InvalidDataException or IOException or OperationCanceledException or TimeoutException;

    private readonly record struct Request(
        byte operation,
        Guid asset,
        Guid lease
    );
}
