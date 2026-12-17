using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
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
            audio,
            rendering,
            context.inputBackend,
            context.audioBackend,
            context.animation,
            context.createStorage(),
            context.adapters.text.CreateBackend(context.selection.text),
            context.adapters.ui.CreateBackend(context.selection.ui),
            new RuntimeContent(context.artifacts, () => new SceneContentSource().CreateScope(context.session.scenes))
        ];

    /// <summary>
    /// Connects controller playback to the property bindings and asset resolver of one scene world.
    /// </summary>
    /// <param name="session">
    /// The session that owns the animated objects.
    /// </param>
    /// <param name="host">
    /// The engine providing the session's current type and serialization registries.
    /// </param>
    /// <returns>
    /// Animation options for this session's module.
    /// </returns>
    public static AnimationRuntimeOptions CreateAnimationOptions(
        RuntimeSession session,
        EngineHost host
    ) {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(host);
        IAssetReferenceResolver? assets = session.options.contentStore is null
                                          ? session.options.referenceResolvers.OfType<IAssetReferenceResolver>().SingleOrDefault()
                                          : session.assets;
        var bindings = new SceneAnimationBindings(session.identities.domainID, host.types, host.serialization, assets);
        return new AnimationRuntimeOptions(applyUnclaimed: bindings.TryApply);
    }

    /// <summary>
    /// Configures audio with explicit muted fallback when device opening fails.
    /// </summary>
    /// <param name="createDevice">
    /// Acquires a device, also used after device loss.
    /// </param>
    /// <param name="settings">
    /// Project settings selected for this playback session.
    /// </param>
    /// <returns>
    /// The session audio backend.
    /// </returns>
    public static AudioBackend CreateAudioBackend(
        Func<IAudioDevice> createDevice,
        AudioProjectSettings settings
    ) {
        ArgumentNullException.ThrowIfNull(createDevice);
        ArgumentNullException.ThrowIfNull(settings);
        return new AudioBackend(Open, createDevice, settings: settings);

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
