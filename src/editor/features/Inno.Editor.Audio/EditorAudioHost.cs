using System;
using System.Collections.Generic;
using Inno.Assets;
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
/// Owns audio devices, previews, and diagnostics for local Editor worlds.
/// </summary>
public sealed class EditorAudioHost : IEditorAudioHost
{
    private readonly SceneContentSource m_sceneContentSource = new();
    private readonly IAssetArtifactLookup m_artifacts;
    private readonly Func<IAudioDevice> m_deviceFactory;
    private readonly DiagnosticHub m_diagnostics;
    private readonly Func<AudioProjectSettings> m_settingsProvider;
    private readonly Dictionary<RuntimeSession, AudioModule> m_sessions = [];
    private readonly TypeCatalog m_types;
    private readonly bool m_allowMutedDeviceFallback;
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
        m_diagnostics = diagnostics;
        m_settingsProvider = settingsProvider ?? (() => new AudioProjectSettings());
        m_deviceFactory = deviceFactory;
        m_allowMutedDeviceFallback = allowMutedDeviceFallback;
    }

    /// <summary>
    /// Creates the reusable feature factory used by Edit and local Preview sessions.
    /// </summary>
    /// <param name="session">
    /// The explicit session owner; it is never exposed through subsystem contracts.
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
        return new AudioBackend(
            CreateDevice,
            m_deviceFactory,
            new AudioRuntimeOptions
            {
                maxVoices = settings.maxVoices,
                decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes,
                automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes
            },
            (
                runtime,
                context
            ) =>
            {
                if ((settings.defaultMixer is not null && !runtime.ApplyMixer(settings.defaultMixer))
                    || !runtime.SetBusVolume(AudioBusID.master, settings.masterVolume)
                ) {
                    throw new InvalidOperationException("The configured Editor mixer or master volume could not be applied.");
                }
                m_sessions.Add(session, runtime);
                context.resources.Own(new SessionAudioRegistration(this, session, runtime));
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
    public IDisposable EnterExecutionScope(RuntimeSession session) => GetRuntime(session).EnterExecutionScope();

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
        foreach ((RuntimeSession session, AudioModule runtime) in m_sessions)
        {
            if (session.options.kind == RuntimeSessionKind.Edit)
            {
                playResources.Own(runtime.SuspendOutput());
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
    /// The preview voice handle, initially in the preparing state.
    /// </returns>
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
        return GetRuntime(session).Play(clip, options ?? AudioPlayOptions.defaultValue);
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
        if (session.options.kind != RuntimeSessionKind.Edit)
        {
            return false;
        }
        return GetRuntime(session).Stop(voice);
    }

    /// <summary>
    /// Stops admitting editor commands. Each session releases its registration during module retirement.
    /// </summary>
    public void Dispose()
    {
        m_disposed = true;
        m_sessions.Clear();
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
        return m_sessions.TryGetValue(session, out AudioModule? runtime)
               ? runtime
               : throw new InvalidOperationException("The runtime session has no active Editor audio lease.");
    }

    private void ReleaseRuntime(
        RuntimeSession session,
        AudioModule runtime
    ) {
        if (!m_sessions.TryGetValue(session, out AudioModule? active)
            || !ReferenceEquals(active, runtime)
        ) {
            return;
        }
        m_sessions.Remove(session);
    }

    private sealed class SessionAudioRegistration(
        EditorAudioHost owner,
        RuntimeSession session,
        AudioModule runtime
    ) : IDisposable
    {
        /// <summary>
        /// Removes only this session's runtime registration from the editor audio owner.
        /// </summary>
        public void Dispose() => owner.ReleaseRuntime(session, runtime);
    }
}
