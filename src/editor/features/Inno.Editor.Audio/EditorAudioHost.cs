using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly Dictionary<RuntimeSession, AudioRuntime> m_sessions = [];
    private readonly List<IAudioDevice> m_pendingDevices = [];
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
    public RuntimeSubsystemBinding BindRuntimeSubsystem(RuntimeSession session)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(session);
        if (session.options.kind is not (RuntimeSessionKind.Edit or RuntimeSessionKind.Preview))
        {
            throw new ArgumentException("Editor audio can only bind Edit and local Preview sessions.", nameof(session));
        }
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
        foreach ((RuntimeSession session, AudioRuntime runtime) in m_sessions)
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
    /// Releases every active audio generation before their owning Editor sessions are torn down.
    /// </summary>
    /// <exception cref="RetirementPendingException">
    /// An audio generation still owns resources that require a later retirement attempt.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed && m_sessions.Count == 0 && m_pendingDevices.Count == 0)
        {
            return;
        }
        m_disposed = true;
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
            if (settings.defaultMixer is not null && !runtime.ApplyMixer(settings.defaultMixer))
            {
                throw new InvalidOperationException("The configured default Editor audio mixer could not be activated.");
            }
            if (!runtime.SetBusVolume(AudioBusID.master, settings.masterVolume))
            {
                throw new InvalidOperationException("The configured Editor master audio volume could not be applied.");
            }
            m_sessions.Add(session, runtime);
            return runtime;
        }
        catch (Exception failure)
        {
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
        m_sessions.Remove(session);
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
