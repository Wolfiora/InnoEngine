using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Editor.Audio;

/// <summary>
/// Coordinates playback, previews and diagnostics for local Editor worlds.
/// </summary>
public sealed class EditorAudioHost : IEditorAudioHost
{
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly IAssetArtifactLookup m_artifacts;
    private readonly Func<IAudioDevice> m_deviceFactory;
    private readonly Func<AudioProjectSettings> m_settingsProvider;
    private readonly HashSet<RuntimeSession> m_sessions = [];
    private readonly Dictionary<RuntimeSession, MixerCandidate?> m_pendingMixers = [];
    private readonly TypeCatalog m_types;
    private readonly bool m_allowMutedDeviceFallback;
    private (RuntimeSession session, AudioVoiceHandle voice)? m_preview;
    private PlayWorkerAudioLease? m_playWorker;
    private IEditorAudioAudition? m_audition;
    private bool m_disposed;

    /// <summary>
    /// Creates the Editor audio host over the active authoring artifact lookup and settings source.
    /// </summary>
    /// <param name="types">
    /// Active type catalog used for provider and mixer extension generations.
    /// </param>
    /// <param name="artifacts">
    /// Authoring artifact lookup used by Edit and local Preview sessions.
    /// </param>
    /// <param name="diagnostics">
    /// Shared Editor diagnostic hub that owns current audio issues.
    /// </param>
    /// <param name="deviceFactory">
    /// Required host-owned backend-neutral device factory.
    /// </param>
    /// <param name="settingsProvider">
    /// Optional host-owned callback that returns the latest isolated audio project settings snapshot.
    /// </param>
    /// <param name="allowMutedDeviceFallback">
    /// Whether a device-factory failure may create a muted runtime instead of failing session startup.
    /// </param>
    public EditorAudioHost(
        TypeCatalog types,
        IAssetArtifactLookup artifacts,
        DiagnosticHub diagnostics,
        Func<IAudioDevice> deviceFactory,
        Func<AudioProjectSettings>? settingsProvider = null,
        bool allowMutedDeviceFallback = true
    ) {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(deviceFactory);
        m_types = types;
        m_artifacts = artifacts;
        m_settingsProvider = settingsProvider ?? (() => new AudioProjectSettings());
        m_deviceFactory = deviceFactory;
        m_allowMutedDeviceFallback = allowMutedDeviceFallback;
    }

    /// <inheritdoc/>
    IEditorAudioAudition? IEditorAudioHost.audition => m_audition;

    /// <summary>
    /// Transfers the project-owned audition endpoint to this Edit host.
    /// </summary>
    /// <param name="audition">
    /// The endpoint to retire before the project closes.
    /// </param>
    public void AttachAudition(IEditorAudioAudition audition)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(audition);
        if (m_audition is not null)
        {
            throw new InvalidOperationException("Edit already owns an audition endpoint.");
        }
        m_audition = audition;
    }

    /// <summary>
    /// Creates an audio backend for an Edit or local Preview session.
    /// </summary>
    /// <param name="session">
    /// The session that owns the audio module.
    /// </param>
    /// <returns>
    /// A factory that creates and releases one isolated audio generation per session.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The session is not an Edit or local Preview session.
    /// </exception>
    public AudioBackend CreateBackend(RuntimeSession session)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(session);
        if (session.options.kind is not (RuntimeSessionKind.Edit or RuntimeSessionKind.Preview))
        {
            throw new ArgumentException("Editor audio can only bind Edit and local Preview sessions.", nameof(session));
        }
        AudioProjectSettings settings = m_settingsProvider();
        bool deferMixer = session.options.kind == RuntimeSessionKind.Edit && settings.defaultMixer is not null;
        if (deferMixer)
        {
            // Edit starts before the authoring catalog has committed the configured mixer.
            settings = new AudioProjectSettings
            {
                maxVoices = settings.maxVoices,
                masterVolume = settings.masterVolume,
                automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes,
                decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes
            };
        }
        return new AudioBackend(
            CreateDevice,
            m_deviceFactory,
            settings: settings,
            register: () =>
            {
                ObjectDisposedException.ThrowIf(m_disposed, this);
                if (!m_sessions.Add(session))
                {
                    throw new InvalidOperationException("The session already has an active audio registration.");
                }
                if (deferMixer) m_pendingMixers.Add(session, null);
                return new SessionAudioRegistration(this, session);
            }
        );
    }

    /// <inheritdoc/>
    public IRuntimeContent CreateContent(RuntimeSession session)
        => new RuntimeContent(m_artifacts, () => m_sceneContentSource.CreateScope(session.scenes));

    /// <summary>
    /// Binds the script-facing audio façade to one session's runtime.
    /// </summary>
    /// <param name="session">
    /// Session whose feature pipeline owns an active Editor audio generation.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope.
    /// </returns>
    public IDisposable EnterExecutionScope(RuntimeSession session)
    {
        AudioModule runtime = GetRuntime(session);
        if (m_pendingMixers.TryGetValue(session, out MixerCandidate? pending))
        {
            AudioMixerAsset? mixer = m_settingsProvider().defaultMixer;
            if (mixer is null || CaptureCandidate(mixer) != pending)
            {
                m_pendingMixers.Remove(session);
                ApplyDefaultMixer(session, runtime, mixer);
            }
        }
        return runtime.EnterExecutionScope();
    }

    /// <inheritdoc/>
    public bool CanPlayPreview(RuntimeSession session)
        => !m_disposed && m_playWorker is null && session.options.kind == RuntimeSessionKind.Edit
           && m_sessions.Contains(session);

    /// <summary>
    /// Requests retirement of isolated audition before Play can take ownership of audio.
    /// </summary>
    /// <returns>
    /// True when there is no pending audition work or the worker has retired.
    /// </returns>
    public bool TryQuiesceAudition() => m_audition?.TryQuiesce() ?? true;

    /// <inheritdoc/>
    public string? GetPreviewBlocker(
        RuntimeSession session,
        AudioClipMetadata metadata
    ) {
        if (!CanPlayPreview(session))
        {
            return "Preview is unavailable in the current Editor session.";
        }
        AudioModule runtime = GetRuntime(session);
        return runtime.deviceState != AudioDeviceState.Ready
               ? $"Audio output is {runtime.deviceState}. See Diagnostics for details."
               : runtime.GetClipDecoderBlocker(metadata);
    }

    /// <summary>
    /// Suspends audio in Edit sessions without changing local Preview audio.
    /// </summary>
    /// <param name="playResources">
    /// The active Play lifetime. It owns each acquired suspension immediately and removes only the
    /// Play suspension when retired, even if a later Edit session fails to suspend.
    /// </param>
    public void SuspendEditAudio(LifetimeScope playResources)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(playResources);
        if (m_playWorker is not null)
        {
            throw new InvalidOperationException("Play Mode already owns audio.");
        }
        m_audition?.Revoke();
        ReleasePreview();
        m_playWorker = playResources.Own(new PlayWorkerAudioLease(this));
        foreach (RuntimeSession session in m_sessions)
        {
            if (session.options.kind == RuntimeSessionKind.Edit)
            {
                playResources.Own(GetRuntime(session).SuspendOutput());
            }
        }
    }

    /// <summary>
    /// Starts an Editor-owned preview voice through an active Edit Mode session.
    /// </summary>
    /// <param name="session">
    /// Active Edit Mode session.
    /// </param>
    /// <param name="clip">
    /// Imported audio clip to preview.
    /// </param>
    /// <param name="options">
    /// Optional playback parameters; omitted values use engine defaults.
    /// </param>
    /// <returns>
    /// The new preview voice handle, or an invalid handle when playback is unavailable.
    /// </returns>
    /// <remarks>
    /// Replaces the current Editor preview without stopping other Edit session audio.
    /// </remarks>
    public AudioVoiceHandle PlayPreview(
        RuntimeSession session,
        AudioClipAsset clip,
        AudioPlayOptions? options = null
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(clip);
        if (session.options.kind != RuntimeSessionKind.Edit)
        {
            throw new ArgumentException("Audio previews require an Edit Mode runtime session.", nameof(session));
        }
        if (!CanPlayPreview(session))
        {
            return default;
        }

        ReleasePreview();
        m_audition?.Revoke();
        AudioVoiceHandle voice = GetRuntime(session).Play(clip, options ?? AudioPlayOptions.defaultValue);
        if (voice.isValid)
        {
            m_preview = (session, voice);
        }
        return voice;
    }

    /// <summary>
    /// Stops one preview voice owned by an active Edit Mode session.
    /// </summary>
    /// <param name="session">
    /// Active Edit Mode session.
    /// </param>
    /// <param name="voice">
    /// Preview voice to stop.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live preview was stopped.
    /// </returns>
    public bool StopPreview(
        RuntimeSession session,
        AudioVoiceHandle voice
    ) {
        ArgumentNullException.ThrowIfNull(session);
        return OwnsPreview(session, voice) && ReleasePreview();
    }

    /// <inheritdoc/>
    public AudioPlaybackState GetPreviewState(
        RuntimeSession session,
        AudioVoiceHandle voice
    ) => OwnsPreview(session, voice) && GetRuntime(session).TryGetVoiceState(voice, out AudioPlaybackState state)
         ? state
         : AudioPlaybackState.Invalid;

    /// <inheritdoc/>
    public bool AuditionMixer(
        RuntimeSession session,
        AudioMixerAsset mixer
    ) {
        if (!CanPlayPreview(session))
        {
            return false;
        }
        ReleasePreview();
        if (m_audition is { } audition)
        {
            return audition.ApplyMixer(mixer);
        }
        if (!GetRuntime(session).ApplyMixer(mixer))
        {
            return false;
        }
        GetRuntime(session).ClearMixerCandidateDiagnostics();
        m_pendingMixers.Remove(session);
        return true;
    }

    /// <inheritdoc/>
    public (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixerState(
        RuntimeSession editSession
    ) {
        if (!CanPlayPreview(editSession)) return null;
        AudioModule runtime = GetRuntime(editSession);
        return m_audition?.CaptureMixer() ?? (runtime.deviceState, runtime.statistics, runtime.CaptureMixerBusStates());
    }

    /// <summary>
    /// Stops admitting editor commands. Each session releases its registration during module retirement.
    /// </summary>
    public void Dispose()
    {
        m_disposed = true;
        m_audition?.Dispose();
        m_audition = null;
        m_preview = null;
        m_pendingMixers.Clear();
        m_sessions.Clear();
    }

    /// <inheritdoc/>
    void IEditorAudioHost.ReleaseLocalPreview() => ReleasePreview();

    /// <inheritdoc/>
    IAudioService? IEditorAudioHost.GetPreviewTransport(
        RuntimeSession session,
        AudioVoiceHandle voice
    ) => OwnsPreview(session, voice) ? GetRuntime(session) : null;

    /// <inheritdoc/>
    void IEditorAudioHost.StopMixerAudition(RuntimeSession session)
    {
        if (m_audition is not null)
        {
            m_audition.Revoke();
            return;
        }
        ApplyDefaultMixer(session, GetRuntime(session), m_settingsProvider().defaultMixer ?? new AudioMixerAsset());
    }

    private void ApplyDefaultMixer(
        RuntimeSession session,
        AudioModule runtime,
        AudioMixerAsset? mixer
    ) {
        if (mixer is null)
        {
            runtime.ClearMixerCandidateDiagnostics();
            return;
        }
        MixerCandidate candidate = CaptureCandidate(mixer);
        if (candidate.status == AssetImportStatus.Pending || (candidate.status is null && mixer.isMissing))
        {
            runtime.ClearMixerCandidateDiagnostics();
            m_pendingMixers[session] = candidate;
            return;
        }
        if (candidate.status == AssetImportStatus.Imported && m_artifacts is AssetPipeline assets
            && assets.TryLoad(candidate.asset, out AudioMixerAsset? committed) && committed is { isMissing: false }
        ) {
            mixer = committed;
        }
        if (m_audition is not null
            && !mixer.isMissing && (!string.IsNullOrWhiteSpace(mixer.mixerTypeId) || mixer.features.Length != 0)
        ) {
            runtime.ClearMixerCandidateDiagnostics();
            return;
        }
        if (runtime.ApplyMixer(mixer))
        {
            return;
        }

        m_pendingMixers[session] = candidate;
    }

    private MixerCandidate CaptureCandidate(AudioMixerAsset mixer)
    {
        AssetImportStatus? status = m_artifacts is AssetPipeline assets
                                    && assets.TryGetInfo(mixer.identity.persistentID, out AssetInfo? info) ? info?.status : null;
        return new MixerCandidate(mixer.identity.persistentID, mixer.contentVersion, m_types.current.version, status);
    }

    private IAudioDevice CreateDevice(IDiagnosticReporter diagnostics)
    {
        try
        {
            return m_deviceFactory();
        }
        catch (Exception exception) when (m_allowMutedDeviceFallback)
        {
            diagnostics.Publish(
                new Diagnostic(
                    "AUDIO_DEVICE_INIT_FAILED",
                    $"The Editor audio output could not start; this audio generation is explicitly muted: {exception.Message}",
                    DiagnosticSeverity.Warning,
                    "AudioAdapter"
                )
            );
            return new MutedAudioDevice();
        }
    }

    private AudioModule GetRuntime(RuntimeSession session)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(session);
        return m_sessions.Contains(session)
               ? session.modules.Get<AudioModule>()
               : throw new InvalidOperationException("The runtime session has no active Editor audio lease.");
    }

    private bool OwnsPreview(
        RuntimeSession session,
        AudioVoiceHandle voice
    ) => !m_disposed && m_preview is { } preview && ReferenceEquals(preview.session, session) && preview.voice == voice;

    private bool ReleasePreview()
    {
        if (m_preview is not { } preview)
        {
            return false;
        }

        bool stopped = GetRuntime(preview.session).Stop(preview.voice);
        m_preview = null;
        return stopped;
    }

    private readonly record struct MixerCandidate(
        Guid asset,
        long contentVersion,
        long typeVersion,
        AssetImportStatus? status
    );

    private sealed class PlayWorkerAudioLease(EditorAudioHost owner) : IDisposable
    {
        /// <inheritdoc/>
        public void Dispose()
        {
            if (ReferenceEquals(owner.m_playWorker, this)) owner.m_playWorker = null;
        }
    }

    private sealed class SessionAudioRegistration(
        EditorAudioHost owner,
        RuntimeSession session
    ) : IDisposable
    {
        private EditorAudioHost? m_owner = owner;

        /// <summary>
        /// Removes only this session's runtime registration from the editor audio owner.
        /// </summary>
        public void Dispose()
        {
            if (m_owner is null) return;
            if (m_owner.m_preview is { } preview && ReferenceEquals(preview.session, session))
            {
                m_owner.m_preview = null;
            }
            m_owner.m_pendingMixers.Remove(session);
            m_owner.m_sessions.Remove(session);
            m_owner = null;
        }
    }
}
