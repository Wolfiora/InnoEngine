using System;
using System.Collections.Generic;
using Inno.Animation.Runtime;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Engine.Default;

/// <summary>
/// Provides explicit default product composition, independent of Editor and Player loop implementations.
/// </summary>
public sealed class DefaultEngine
{
    /// <summary>
    /// Creates the platform objects consumed by the default session modules.
    /// </summary>
    /// <param name="context">
    /// The selected platform adapters and session resources.
    /// </param>
    /// <returns>
    /// The fixed backend set for the session.
    /// </returns>
    public IReadOnlyList<object> CreateSessionBackends(EngineSessionComposition context)
        => [
            context.inputSource.CreateBackend(),
            new AnimationRuntimeOptions(),
            context.createStorage(),
            context.adapters.text.CreateBackend(context.selection.text),
            context.adapters.ui.CreateBackend(context.selection.ui),
            new RuntimeContent(context.artifacts, () => new SceneContentSource().CreateScope(context.session.scenes)),
            context.audioOverride ?? CreateAudioBackend(
                () => context.adapters.audio.CreateDevice(context.selection.audio),
                context.audioSettings
            )
        ];

    /// <summary>
    /// Configures audio with explicit muted fallback when device opening fails.
    /// </summary>
    /// <param name="createDevice">
    /// Acquires a device, also used after device loss.
    /// </param>
    /// <param name="audioSettings">
    /// Reads the active project settings.
    /// </param>
    /// <returns>
    /// The session audio backend.
    /// </returns>
    public static AudioBackend CreateAudioBackend(
        Func<IAudioDevice> createDevice,
        Func<AudioProjectSettings> audioSettings
    ) {
        AudioProjectSettings settings = audioSettings();
        return new AudioBackend(
            Open,
            createDevice,
            new AudioRuntimeOptions
            {
                maxVoices = settings.maxVoices,
                decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes,
                automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes
            },
            (
                runtime,
                _
            ) =>
            {
                if ((settings.defaultMixer is not null && !runtime.ApplyMixer(settings.defaultMixer))
                    || !runtime.SetBusVolume(AudioBusID.master, settings.masterVolume)
                ) {
                    throw new InvalidOperationException("The configured audio mixer or volume could not be applied.");
                }
            }
        );

        IAudioDevice Open(IDiagnosticReporter diagnostics)
        {
            try
            {
                return createDevice();
            }
            catch (Exception exception)
            {
                diagnostics.Publish(
                    new Diagnostic(
                        "AUDIO_DEVICE_INIT_FAILED",
                        $"Audio output could not start; this session is explicitly muted: {exception.Message}",
                        DiagnosticSeverity.Warning,
                        "AudioAdapter"
                    )
                );
                return new MutedAudioDevice();
            }
        }
    }
}
