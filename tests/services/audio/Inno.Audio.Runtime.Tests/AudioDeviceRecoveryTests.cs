using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Audio.Runtime;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Testing.Runtime;

namespace Inno.Audio.Runtime.Tests;

[Collection(nameof(AudioRuntimeFixture))]
public sealed class AudioDeviceRecoveryTests : AudioRuntimeFixture
{
    [Fact]
    public void OfflineSamplesAreAvailableThroughAudioRuntime()
    {
        var device = new ReadyAudioDevice
        {
            deviceState = AudioDeviceState.Offline,
            offlineSample = 0.25f
        };
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.offline", "Offline"));
        using AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => device, reporter: reporter)
        );
        var samples = new float[4];
        float[] expected = [0.25f, 0.25f, 0.25f, 0.25f];

        runtime.RenderOffline(samples);

        Assert.Equal(expected, samples);
    }

    [Fact]
    public void OfflineGenerationDoesNotAttemptHardwareRecovery()
    {
        var device = new ReadyAudioDevice { deviceState = AudioDeviceState.Offline };
        int recoveryAttempts = 0;
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.offline", "Offline"));
        using AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => device, reporter: reporter, recover: () =>
                {
                    recoveryAttempts++;
                    return new ReadyAudioDevice();
                })
        );

        runtime.Update(10f);

        Assert.Equal(AudioDeviceState.Offline, runtime.deviceState);
        Assert.Equal(0, recoveryAttempts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PendingClipRetirementPreservesDeviceAndRetriesExactlyOnce(bool playing)
    {
        var device = new ReadyAudioDevice();
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.pending", "Pending"));
        AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => device, reporter: reporter)
        );
        AudioClipAsset clip = CreateClip(48_000);
        if (playing)
        {
            runtime.Play(clip);
            runtime.Update(0);
        }
        else
        {
            await runtime.PreloadAsync(clip);
        }
        device.pendingClipRetirements = 1;

        Assert.Throws<RetirementPendingException>(runtime.Dispose);
        Assert.Equal(0, device.disposals);
        Assert.Equal(0, device.busRetirements);
        Assert.Throws<InvalidOperationException>(() => runtime.Play(clip));

        runtime.Dispose();
        Assert.Equal(2, device.clipRetirements);
        Assert.Equal(1, device.busRetirements);
        Assert.Equal(1, device.disposals);
        runtime.Dispose();
        Assert.Equal(1, device.disposals);
    }

    [Fact]
    public void PendingBusRetirementDoesNotDestroyTheDeviceBeforeRetry()
    {
        var device = new ReadyAudioDevice { pendingBusRetirements = 1 };
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.bus", "Bus"));
        AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => device, reporter: reporter)
        );
        Assert.Throws<RetirementPendingException>(runtime.Dispose);
        Assert.Equal(0, device.disposals);
        runtime.Dispose();
        Assert.Equal(2, device.busRetirements);
        Assert.Equal(1, device.disposals);
    }

    [Fact]
    public void PendingReplacementRetirementDrainsBeforePublishingTheNewDevice()
    {
        var previous = new ReadyAudioDevice { pendingBusRetirements = 1 };
        var replacement = new ReadyAudioDevice();
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.replacement", "Replacement"));
        using AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => previous, reporter: reporter)
        );
        AudioVoiceHandle oldVoice = runtime.Play(CreateClip(48_000));
        runtime.ReplaceDevice(replacement);
        Assert.Equal(2, previous.busRetirements);
        Assert.Equal(1, previous.disposals);
        Assert.Equal(0, replacement.disposals);
        Assert.False(runtime.Stop(oldVoice));
        Assert.True(runtime.TryGetVoiceState(oldVoice, out AudioPlaybackState completed));
        Assert.Equal(AudioPlaybackState.Completed, completed);
        Assert.NotEqual("Faulted", m_modules.generations.state.ToString());
    }

    [Fact]
    public void CandidateCleanupFailureFaultsInsteadOfReportingRecoverableMixerFailure()
    {
        using AudioModule runtime = CreateRuntime();
        runtime.Update(0);
        RetirementProviderFirst.fail = true;
        RetirementProviderSecond.failConstruction = true;
        try
        {
            Assert.ThrowsAny<Exception>(m_types.Rebuild);
            Assert.Equal("Faulted", m_modules.generations.state.ToString());
            Assert.Throws<InvalidOperationException>(() => runtime.ApplyMixer(new AudioMixerAsset()));
        }
        finally
        {
            RetirementProviderFirst.fail = false;
            RetirementProviderSecond.failConstruction = false;
        }
    }

    [Fact]
    public async Task CacheRetirementAttemptsEveryClipBeforeDeviceDisposal()
    {
        var device = new ReadyAudioDevice();
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.retire", "Retire"));
        AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => device, reporter: reporter)
        );
        await runtime.PreloadAsync(CreateClip(4800));
        await runtime.PreloadAsync(CreateClip(9600));
        device.failClipRetirement = true;
        Assert.ThrowsAny<Exception>(runtime.Dispose);
        Assert.Equal(2, device.clipRetirements);
        Assert.Equal(1, device.disposals);
        runtime.Dispose();
    }

    [Fact]
    public void FailedOldDeviceRetirementConsumesCandidateAndFaultsWithoutFalseRecovery()
    {
        var previous = new ReadyAudioDevice { failDisposal = true };
        var candidate = new ReadyAudioDevice();
        using DiagnosticReporter reporter = new DiagnosticHub().CreateReporter(new DiagnosticSource("test.replace", "Replace"));
        AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => previous, reporter: reporter)
        );
        Assert.Throws<AggregateException>(() => runtime.ReplaceDevice(candidate));
        Assert.Equal(1, previous.disposals);
        Assert.Equal(1, candidate.disposals);
        Assert.Equal("Faulted", m_modules.generations.state.ToString());
        Assert.Throws<InvalidOperationException>(() => runtime.Update(0));
        previous.failDisposal = false;
        runtime.Dispose();
    }

    [Fact]
    public void RecoveryClearsMutedAndRecoveryFailureDiagnostics()
    {
        var diagnostics = new DiagnosticHub();
        var sink = new RecordingSink();
        diagnostics.RegisterSink(sink);
        using DiagnosticReporter reporter = diagnostics.CreateReporter(new DiagnosticSource("test.device", "Device"));
        using AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => new MutedAudioDevice(), reporter: reporter)
        );
        Assert.Contains(sink.issues, issue => issue.code == "AUDIO_NO_DEVICE");
        Assert.False(runtime.TryRecoverDevice(static () => throw new InvalidOperationException("Device unavailable.")));
        Assert.Contains(sink.issues, issue => issue.code == "AUDIO_DEVICE_RECOVERY_FAILED");
        Assert.True(runtime.TryRecoverDevice(static () => new ReadyAudioDevice()));
        Assert.DoesNotContain(sink.issues, issue => issue.code is "AUDIO_NO_DEVICE" or "AUDIO_DEVICE_RECOVERY_FAILED");
    }

    [Fact]
    public void RecoveredMixerResolvesItsPreviousMissingDiagnostic()
    {
        var diagnostics = new DiagnosticHub();
        var sink = new RecordingSink();
        diagnostics.RegisterSink(sink);
        using DiagnosticReporter reporter = diagnostics.CreateReporter(new DiagnosticSource("test.mixer", "Mixer"));
        using AudioModule runtime = ModuleFixture.Start<AudioModule>(
            new AudioOutput(),
            m_types,
            m_events,
            new Inno.Runtime.Contracts.RuntimeContent(m_artifacts, () => Inno.References.ContentReadScope.empty),
            new Inno.Audio.Runtime.AudioBackend(_ => new MutedAudioDevice(), reporter: reporter)
        );
        var mixer = new AudioMixerAsset { mixerTypeId = "tests.unavailable" };
        Assert.False(runtime.ApplyMixer(mixer));
        Assert.Contains(sink.issues, issue => issue.code == "AUDIO_MIXER_EXTENSION_MISSING");
        mixer.mixerTypeId = string.Empty;
        Assert.True(runtime.ApplyMixer(mixer));
        Assert.DoesNotContain(sink.issues, issue => issue.code == "AUDIO_MIXER_EXTENSION_MISSING");
    }

    [Fact]
    public void MixerExtensionBuildsOpenBusGraphAndMissingCandidateKeepsLastGood()
    {
        using AudioModule runtime = CreateRuntime();
        var mixer = new AudioMixerAsset { mixerTypeId = "tests.audio.mixer" };

        Assert.True(runtime.ApplyMixer(mixer));
        Assert.True(runtime.SetBusVolume(new AudioBusID("tests.audio.bus.music"), 0.5f));

        mixer.mixerTypeId = "tests.audio.missing";
        Assert.False(runtime.ApplyMixer(mixer));
        Assert.True(runtime.SetBusMuted(new AudioBusID("tests.audio.bus.music"), true));
    }

    [Fact]
    public void AuthoredMixerKeepsMasterControlsAndRejectedRoutingKeepsLastGoodSnapshot()
    {
        using AudioModule runtime = CreateRuntime();
        var music = new AudioBusID("music");
        Assert.True(runtime.SetBusVolume(AudioBusID.master, 0.3f));
        var mixer = new AudioMixerAsset
        {
            buses = [new AudioMixerBusConfiguration { id = music.value, volume = 0.6f, muted = true }]
        };

        Assert.True(runtime.ApplyMixer(mixer));
        IReadOnlyList<AudioMixerBusState> snapshot = runtime.CaptureMixerBusStates();
        Assert.Equal(0.3f, Assert.Single(snapshot, bus => bus.id == AudioBusID.master).volume);
        Assert.Equal(new AudioMixerBusState(music, AudioBusID.master, 0.6f, true, false), Assert.Single(snapshot, bus => bus.id == music));
        Assert.True(runtime.SetBusMuted(music, false));
        mixer.buses = [new AudioMixerBusConfiguration { id = music.value, parent = music.value }];
        Assert.False(runtime.ApplyMixer(mixer));

        Assert.False(Assert.Single(runtime.CaptureMixerBusStates(), bus => bus.id == music).muted);
        Assert.True(Assert.Single(snapshot, bus => bus.id == music).muted);
    }

    [Fact]
    public void DeviceReplacementCompletesOldHandlesAndUsesANewGeneration()
    {
        AudioClipAsset clip = CreateClip(frameCount: 480_000);
        using AudioModule runtime = CreateRuntime();
        AudioVoiceHandle oldVoice = runtime.Play(clip);
        runtime.Update(0f);

        runtime.ReplaceDevice(new MutedAudioDevice());
        AudioVoiceHandle newVoice = runtime.Play(clip);

        Assert.NotEqual(oldVoice.ownerGeneration, newVoice.ownerGeneration);
        Assert.True(runtime.TryGetVoiceState(oldVoice, out AudioPlaybackState state));
        Assert.Equal(AudioPlaybackState.Completed, state);
        Assert.False(runtime.Stop(oldVoice));
    }

    [Fact]
    public void RecoveryCandidatePreservesTheLastGoodMixerGraph()
    {
        using AudioModule runtime = CreateRuntime();
        var mixer = new AudioMixerAsset { mixerTypeId = "tests.audio.mixer" };
        Assert.True(runtime.ApplyMixer(mixer));
        var music = new AudioBusID("tests.audio.bus.music");
        Assert.True(runtime.SetBusVolume(music, 0.25f));
        Assert.True(runtime.SetBusPaused(music, true));
        var replacement = new ReadyAudioDevice();

        Assert.True(runtime.TryRecoverDevice(() => replacement));

        Assert.Equal(AudioDeviceState.Ready, runtime.deviceState);
        Assert.Equal(0.25f, replacement.GetBusVolume(music));
        Assert.True(replacement.GetBusPaused(music));
    }
}
