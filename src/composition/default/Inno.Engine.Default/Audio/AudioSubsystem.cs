using System;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;

namespace Inno.Engine.Default;

internal sealed class AudioSubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => context.audioOverride ?? CreateBinding(
            context.session,
            context.artifacts,
            () => context.adapters.audio.CreateDevice(context.selection.audio),
            context.audioSettings
        );

    internal static RuntimeSubsystemBinding CreateBinding(
        RuntimeSession session,
        IAssetArtifactLookup artifacts,
        Func<IAudioDevice> createDevice,
        Func<AudioProjectSettings> audioSettings
    ) => RuntimeSubsystemBinding.For(owner => CreateRuntime(session, artifacts, createDevice, audioSettings, owner));

    private static AudioRuntime CreateRuntime(
        RuntimeSession session,
        IAssetArtifactLookup artifacts,
        Func<IAudioDevice> createDevice,
        Func<AudioProjectSettings> audioSettings,
        RuntimeSubsystemContext owner
    ) {
        var sceneContentSource = new SceneContentSource();
        DiagnosticReporter diagnostics = owner.resources.Own(
            owner.diagnostics.CreateReporter(
                new DiagnosticSource($"inno.audio.{session.sessionID}", "Audio")
            )
        );
        IAudioDevice device;
        try
        {
            device = createDevice();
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
            device = new MutedAudioDevice();
        }
        AudioRuntime? runtime = null;
        try
        {
            AudioProjectSettings settings = audioSettings()
                                            ?? throw new InvalidOperationException("The audio settings source returned null.");
            runtime = new AudioRuntime(
                owner.types,
                device,
                artifacts,
                owner.events,
                diagnostics,
                new AudioRuntimeOptions
                {
                    maxVoices = settings.maxVoices,
                    decodedCacheBudgetBytes = settings.decodedCacheBudgetBytes,
                    automaticStreamingThresholdBytes = settings.automaticStreamingThresholdBytes
                },
                contentScopeProvider: () => sceneContentSource.CreateScope(session.scenes),
                deviceRecoveryFactory: createDevice
            );
            if (settings.defaultMixer is not null && !runtime.ApplyMixer(settings.defaultMixer))
            {
                throw new InvalidOperationException("The configured default mixer could not be activated.");
            }
            if (!runtime.SetBusVolume(AudioBusID.master, settings.masterVolume))
            {
                throw new InvalidOperationException("The configured master volume could not be applied.");
            }
            return runtime;
        }
        catch (Exception failure)
        {
            try
            {
                if (runtime is null)
                {
                    device.Dispose();
                }
                else
                {
                    runtime.Dispose();
                }
            }
            catch (Exception cleanup)
            {
                throw new AggregateException("Audio composition and rollback failed.", failure, cleanup);
            }
            throw;
        }
    }
}
