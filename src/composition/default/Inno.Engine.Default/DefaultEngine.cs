using System;
using System.Collections.Generic;
using Inno.Animation.Runtime;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Rendering.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Storage.Runtime;
using Inno.Text.Runtime;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

/// <summary>
/// Provides explicit default product composition, independent of Editor and Player loop implementations.
/// </summary>
public sealed class DefaultEngine
{
    /// <summary>
    /// Gets the shared execution context that binds input for the active session frame.
    /// </summary>
    public InputExecutionContext input { get; } = new();

    /// <summary>
    /// Gets the output shared by the application's playback sessions.
    /// </summary>
    public AudioOutput audio { get; } = new();

    /// <summary>
    /// Gets the destination for requests from all local sessions.
    /// </summary>
    public RenderOutput rendering { get; } = new();

    /// <summary>
    /// Composes the default modules and services for one session.
    /// </summary>
    /// <param name="context">
    /// The selected platform adapters and session resources.
    /// </param>
    /// <returns>
    /// Built-in module factories and the services they consume during startup.
    /// </returns>
    public IReadOnlyList<object> CreateSessionServices(EngineSessionComposition context)
        => [
            RuntimeModuleFactory.For<InputModule>(),
            RuntimeModuleFactory.For<AnimationModule>(),
            RuntimeModuleFactory.For<StorageModule>(),
            RuntimeModuleFactory.For<TextModule>(),
            RuntimeModuleFactory.For<UIModule>(),
            RuntimeModuleFactory.For<AudioModule>(),
            RuntimeModuleFactory.For<RenderModule>(),
            input,
            audio,
            rendering,
            context.inputBackend,
            context.audioOverride ?? CreateAudioBackend(
                () => context.adapters.audio.CreateDevice(context.selection.audio),
                context.audioSettings
            ),
            new RenderBackend(),
            new AnimationRuntimeOptions(),
            context.createStorage(),
            context.adapters.text.CreateBackend(context.selection.text),
            context.adapters.ui.CreateBackend(context.selection.ui),
            new RuntimeContent(context.artifacts, () => new SceneContentSource().CreateScope(context.session.scenes))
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
            settings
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
