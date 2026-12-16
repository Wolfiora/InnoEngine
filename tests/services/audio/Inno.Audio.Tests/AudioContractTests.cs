using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Audio;

namespace Inno.Audio.Tests;

public sealed class AudioContractTests
{
    private readonly AudioExecutionContext m_audioExecutionContext = new();
    private readonly AudioClipMetadataCodec m_audioClipMetadataCodec = new();

    [Fact]
    public void ExecutionContextForwardsFacadeAndEnforcesLifoDisposal()
    {
        var outer = new FakeAudioService(1);
        var inner = new FakeAudioService(2);
        IDisposable outerScope = m_audioExecutionContext.EnterScope(outer);
        IDisposable innerScope = m_audioExecutionContext.EnterScope(inner);

        Assert.Same(inner.capabilities, Audio.capabilities);
        Assert.Throws<InvalidOperationException>(outerScope.Dispose);
        innerScope.Dispose();
        Assert.Same(outer.capabilities, Audio.capabilities);
        outerScope.Dispose();
        Assert.Throws<InvalidOperationException>(() => _ = Audio.dspTime);
    }

    [Fact]
    public void MixerBuilderProducesParentBeforeChildGraphWithMasterBus()
    {
        var builder = new AudioMixerBuilder();
        var music = new AudioBusID("game.audio.bus.music");
        var ambience = new AudioBusID("game.audio.bus.ambience");
        builder.AddBus(ambience, music);
        builder.AddBus(music, AudioBusID.master);
        builder.AddProcessor(
            music,
            new AudioProcessorConfiguration(
                AudioProcessorID.lowPass,
                [new AudioProcessorParameter(new AudioParameterID("frequency"), 12000f)]
            )
        );

        AudioMixer mixer = builder.Build();

        Assert.Equal([AudioBusID.master, music, ambience], Enumerable.Select(mixer.buses, static bus => bus.id));
        Assert.Single(mixer.buses[1].processors);
    }

    [Fact]
    public void MixerBuilderRejectsMissingParentsAndCycles()
    {
        var missingParent = new AudioMixerBuilder();
        missingParent.AddBus(new AudioBusID("game.audio.bus.music"), new AudioBusID("missing"));
        Assert.Throws<InvalidOperationException>(missingParent.Build);

        var cycle = new AudioMixerBuilder();
        var first = new AudioBusID("game.audio.bus.first");
        var second = new AudioBusID("game.audio.bus.second");
        cycle.AddBus(first, second);
        cycle.AddBus(second, first);
        Assert.Throws<InvalidOperationException>(cycle.Build);
    }

    [Fact]
    public void MetadataCodecRoundTripsCompactRuntimeHeader()
    {
        var expected = new AudioClipMetadata(AudioCodecID.flac, 2, 48_000, 96_000, 123_456);

        byte[] payload = m_audioClipMetadataCodec.Encode(expected);
        AudioClipMetadata actual = m_audioClipMetadataCodec.Decode(payload);

        Assert.Equal(expected, actual);
        Assert.Equal(TimeSpan.FromSeconds(2), actual.duration);
        Assert.Throws<InvalidOperationException>(() => m_audioClipMetadataCodec.Decode(payload.AsSpan(1)));
    }

    [Fact]
    public void MetadataCodecPreservesRequiredExternalDecoderFlag()
    {
        var metadata = new AudioClipMetadata(new AudioCodecID("tests/external"), 1, 48_000, 100, 100)
        {
            requiresStreamDecoder = true
        };

        byte[] payload = m_audioClipMetadataCodec.Encode(metadata);

        Assert.True(m_audioClipMetadataCodec.Decode(payload).requiresStreamDecoder);
    }

    [Fact]
    public void DeviceHandleGenerationRejectsStaleHandles()
    {
        var first = new FakeAudioService(41);
        var replacement = new FakeAudioService(42);
        AudioVoiceHandle voice = first.CreateTestVoice();

        Assert.True(first.Owns(voice));
        Assert.False(replacement.Owns(voice));
    }

    private sealed class FakeAudioService(uint generation) : IAudioService
    {
        private readonly AudioVoiceAllocator m_voices = new();

        public AudioCapabilities capabilities { get; } = new(true, true, true, 4, 48_000);

        public AudioDeviceState deviceState => AudioDeviceState.Ready;

        public double dspTime => generation;

        public AudioStatistics statistics => default;

        public AudioVoiceHandle CreateTestVoice() => m_voices.Allocate();

        public bool Owns(AudioVoiceHandle voice) => voice.isValid && voice.ownerGeneration == m_voices.generation;

        public AudioVoiceHandle Play(AudioClipAsset clip)
        {
            ArgumentNullException.ThrowIfNull(clip);
            return CreateTestVoice();
        }

        public AudioVoiceHandle Play(
            AudioClipAsset clip,
            AudioPlayOptions options
        ) => Play(clip);

        public AudioVoiceHandle PlayScheduled(
            AudioClipAsset clip,
            double scheduledDspTime,
            AudioPlayOptions options
        ) => Play(clip);

        public bool Stop(AudioVoiceHandle voice) => Owns(voice);

        public bool Pause(AudioVoiceHandle voice) => Owns(voice);

        public bool Resume(AudioVoiceHandle voice) => Owns(voice);

        public bool Seek(
            AudioVoiceHandle voice,
            TimeSpan position
        ) => Owns(voice) && position >= TimeSpan.Zero;

        public bool SetVoiceParameters(
            AudioVoiceHandle voice,
            AudioVoiceParameters parameters
        ) => Owns(voice);

        public bool TryGetVoiceState(
            AudioVoiceHandle voice,
            out AudioPlaybackState playbackState
        ) {
            playbackState = Owns(voice) ? AudioPlaybackState.Playing : AudioPlaybackState.Invalid;
            return playbackState != AudioPlaybackState.Invalid;
        }

        public bool SetBusVolume(
            AudioBusID bus,
            float volume
        ) => bus.isValid && volume >= 0f;

        public bool SetBusMuted(
            AudioBusID bus,
            bool muted
        ) => bus.isValid;

        public bool SetBusPaused(
            AudioBusID bus,
            bool paused
        ) => bus.isValid;

        public ValueTask PreloadAsync(
            AudioClipAsset clip,
            AudioClipLoadMode loadMode = AudioClipLoadMode.Automatic,
            CancellationToken cancellationToken = default
        ) {
            ArgumentNullException.ThrowIfNull(clip);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public void ReleasePreload(AudioClipAsset clip) => ArgumentNullException.ThrowIfNull(clip);
    }
}
