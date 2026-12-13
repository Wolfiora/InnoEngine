using System;
using System.Collections.Generic;
using System.Linq;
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
/// Owns Editor audio devices, previews, diagnostics, and isolated Play Mode audio generations.
/// </summary>
public sealed class EditorAudioHost : IEditorAudioHost
{
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly IAssetArtifactLookup m_artifacts;
    private readonly Func<IAudioDevice> m_deviceFactory;
    private readonly DiagnosticHub m_diagnostics;
    private readonly Func<AudioProjectSettings> m_settingsProvider;
    private readonly Dictionary<RuntimeSession, AudioRuntime> m_sessions = [];
    private readonly Dictionary<RuntimeSession, MixerCandidate> m_pendingMixers = [];
    private readonly List<IAudioDevice> m_pendingDevices = [];
    private readonly TypeCatalog m_types;
    private readonly bool m_allowMutedDeviceFallback;
    private (RuntimeSession session, AudioVoiceHandle voice)? m_preview;
    private RuntimeSession? m_playSession;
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
    /// Authoring artifact lookup shared by Edit and isolated Play sessions.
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
        m_diagnostics = diagnostics;
        m_settingsProvider = settingsProvider ?? (() => new AudioProjectSettings());
        m_deviceFactory = deviceFactory;
        m_allowMutedDeviceFallback = allowMutedDeviceFallback;
    }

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
    /// Creates the reusable feature factory used by Edit and Play runtime sessions.
    /// </summary>
    /// <param name="session">
    /// The explicit session owner; it is never exposed through subsystem contracts.
    /// </param>
    /// <returns>
    /// A factory that creates and releases one isolated audio generation per session.
    /// </returns>
    public RuntimeSubsystemBinding BindRuntimeSubsystem(RuntimeSession session)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return RuntimeSubsystemBinding.For(context =>
        {
            AudioRuntime runtime = CreateRuntime(session, context);
            context.resources.Own(new SessionAudioRegistration(this, session, runtime));
            return runtime;
        });
    }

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
        AudioRuntime runtime = GetRuntime(session);
        if (m_pendingMixers.TryGetValue(session, out var pending))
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
        => !m_disposed && m_playSession is null && m_playWorker is null && session.options.kind == RuntimeSessionKind.Edit
           && m_sessions.ContainsKey(session);

    /// <inheritdoc/>
    public IDisposable SuspendForPlayWorker()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_playSession is not null || m_playWorker is not null)
        {
            throw new InvalidOperationException("Play Mode already owns audio.");
        }
        var lease = new PlayWorkerAudioLease(this);
        m_audition?.Revoke();
        ReleasePreview();
        SetEditOutputSuspended(true);
        m_playWorker = lease;
        return lease;
    }

    /// <inheritdoc/>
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
        AudioRuntime runtime = GetRuntime(session);
        return runtime.deviceState != AudioDeviceState.Ready
               ? $"Audio output is {runtime.deviceState}. See Diagnostics for details."
               : runtime.GetClipDecoderBlocker(metadata);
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
    ) => (CanPlayPreview(editSession) ? m_audition?.CaptureMixer() : null)
         ?? (!m_disposed && m_sessions.TryGetValue(m_playSession ?? editSession, out AudioRuntime? runtime)
             ? (runtime.deviceState, runtime.statistics, runtime.CaptureMixerBusStates())
             : null);

    /// <summary>
    /// Releases every active audio generation before their owning Editor sessions are torn down.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// An audio generation still owns resources that require a later retirement attempt.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed && m_sessions.Count == 0 && m_pendingDevices.Count == 0 && m_audition is null)
        {
            return;
        }
        m_disposed = true;
        m_audition?.Dispose();
        m_audition = null;
        m_preview = null;
        m_pendingMixers.Clear();
        List<Exception>? failures = null;
        foreach (KeyValuePair<RuntimeSession, AudioRuntime> entry in m_sessions.Reverse().ToArray())
        {
            try
            {
                entry.Value.Dispose();
                m_sessions.Remove(entry.Key);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        for (int index = m_pendingDevices.Count - 1; index >= 0; index--)
        {
            try
            {
                m_pendingDevices[index].Dispose();
                m_pendingDevices.RemoveAt(index);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        if (failures is not null)
        {
            throw new RetirementPendingException(
                "One or more Editor audio generations remain owned and could not be released.",
                new AggregateException("Editor audio retirement failed.", failures)
            );
        }
    }

    internal IEditorAudioAudition? audition => m_audition;

    internal void ReleaseLocalPreview() => ReleasePreview();

    private AudioRuntime CreateRuntime(
        RuntimeSession session,
        RuntimeSubsystemContext context
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(session);
        if (m_sessions.ContainsKey(session))
        {
            throw new InvalidOperationException("The runtime session already owns an Editor audio generation.");
        }
        if (session.options.kind == RuntimeSessionKind.Play
            && (m_playWorker is not null || m_sessions.Keys.Any(static active => active.options.kind == RuntimeSessionKind.Play))
        ) {
            throw new InvalidOperationException("Only one isolated Play Mode audio generation may be active.");
        }

        AudioProjectSettings settings = m_settingsProvider()
                                        ?? throw new InvalidOperationException("The audio settings provider returned null.");
        DiagnosticReporter diagnostics = context.resources.Own(
            m_diagnostics.CreateReporter(
                new DiagnosticSource($"inno.editor.audio.{session.sessionID}", $"Audio ({session.options.kind})")
            )
        );
        IAudioDevice device = CreateDevice(diagnostics);
        AudioRuntime? runtime = null;
        try
        {
            runtime = new AudioRuntime(
                m_types,
                device,
                m_artifacts,
                session.events,
                diagnostics,
                new AudioRuntimeOptions
                {
                    maxVoices = settings.maxVoices,
                    decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes,
                    automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes
                },
                contentScopeProvider: () => m_sceneContentSource.CreateScope(session.scenes),
                deviceRecoveryFactory: m_deviceFactory
            );
            if (!runtime.SetBusVolume(AudioBusID.master, settings.masterVolume))
            {
                throw new InvalidOperationException("The configured Editor master audio volume could not be applied.");
            }
            ApplyDefaultMixer(session, runtime, settings.defaultMixer);
            if (session.options.kind == RuntimeSessionKind.Play)
            {
                m_audition?.Revoke();
                ReleasePreview();
                SetEditOutputSuspended(true);
                m_playSession = session;
            }
            else if (session.options.kind == RuntimeSessionKind.Edit && (m_playSession is not null || m_playWorker is not null))
            {
                runtime.SetHostOutputSuspended(true);
            }
            m_sessions.Add(session, runtime);
            return runtime;
        }
        catch (Exception failure)
        {
            m_pendingMixers.Remove(session);
            try
            {
                if (runtime is not null)
                {
                    runtime.Dispose();
                }
                else
                {
                    device.Dispose();
                }
            }
            catch (Exception cleanup)
            {
                if (runtime is not null)
                {
                    if (!m_sessions.ContainsKey(session))
                    {
                        m_sessions.Add(session, runtime);
                    }
                }
                else
                {
                    m_pendingDevices.Add(device);
                }
                throw new AggregateException("Editor audio startup and rollback failed.", failure, cleanup);
            }
            throw;
        }
    }

    private void ApplyDefaultMixer(
        RuntimeSession session,
        AudioRuntime runtime,
        AudioMixerAsset? mixer
    ) {
        if (mixer is null)
        {
            runtime.ClearMixerCandidateDiagnostics();
            return;
        }
        MixerCandidate candidate = CaptureCandidate(mixer);
        if (session.options.kind == RuntimeSessionKind.Edit
            && (candidate.status == AssetImportStatus.Pending || (candidate.status is null && mixer.isMissing))
        ) {
            runtime.ClearMixerCandidateDiagnostics();
            m_pendingMixers[session] = candidate;
            return;
        }
        if (candidate.status == AssetImportStatus.Imported && m_artifacts is AssetPipeline assets
            && assets.TryLoad(candidate.asset, out AudioMixerAsset? committed) && committed is { isMissing: false }
        ) {
            mixer = committed;
        }
        if (session.options.kind == RuntimeSessionKind.Edit && m_audition is not null
            && !mixer.isMissing && (!string.IsNullOrWhiteSpace(mixer.mixerTypeId) || mixer.features.Length != 0)
        ) {
            runtime.ClearMixerCandidateDiagnostics();
            return;
        }
        if (runtime.ApplyMixer(mixer))
        {
            return;
        }
        if (session.options.kind != RuntimeSessionKind.Edit)
        {
            throw new InvalidOperationException("The configured default Editor audio mixer could not be activated.");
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

    private AudioRuntime GetRuntime(RuntimeSession session)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(session);
        return m_sessions.TryGetValue(session, out AudioRuntime? runtime)
               ? runtime
               : throw new InvalidOperationException("The runtime session has no active Editor audio lease.");
    }

    private void ReleaseRuntime(
        RuntimeSession session,
        AudioRuntime runtime
    ) {
        if (!m_sessions.TryGetValue(session, out AudioRuntime? active)
            || !ReferenceEquals(active, runtime)
        ) {
            return;
        }
        runtime.Dispose();
        if (m_preview is { } preview && ReferenceEquals(preview.session, session))
        {
            m_preview = null;
        }
        if (ReferenceEquals(m_playSession, session))
        {
            SetEditOutputSuspended(false);
            m_playSession = null;
        }
        m_sessions.Remove(session);
        m_pendingMixers.Remove(session);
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

    private void SetEditOutputSuspended(bool suspended)
    {
        List<AudioRuntime> updated = [];
        try
        {
            foreach ((RuntimeSession session, AudioRuntime runtime) in m_sessions)
            {
                if (session.options.kind == RuntimeSessionKind.Edit)
                {
                    runtime.SetHostOutputSuspended(suspended);
                    updated.Add(runtime);
                }
            }
        }
        catch (Exception failure)
        {
            List<Exception> failures = [failure];
            foreach (AudioRuntime runtime in updated.AsEnumerable().Reverse())
            {
                try
                {
                    runtime.SetHostOutputSuspended(!suspended);
                }
                catch (Exception rollbackFailure)
                {
                    failures.Add(rollbackFailure);
                }
            }
            if (failures.Count > 1)
            {
                throw new AggregateException("Editor audio mode transition and rollback failed.", failures);
            }
            throw;
        }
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
            if (!ReferenceEquals(owner.m_playWorker, this))
            {
                return;
            }
            if (!owner.m_disposed)
            {
                owner.SetEditOutputSuspended(false);
            }
            owner.m_playWorker = null;
        }
    }

    private sealed class SessionAudioRegistration(
        EditorAudioHost owner,
        RuntimeSession session,
        AudioRuntime runtime
    ) : IDisposable
    {
        /// <summary>
        /// Removes only this session's runtime registration from the editor audio owner.
        /// </summary>
        public void Dispose() => owner.ReleaseRuntime(session, runtime);
    }
}
