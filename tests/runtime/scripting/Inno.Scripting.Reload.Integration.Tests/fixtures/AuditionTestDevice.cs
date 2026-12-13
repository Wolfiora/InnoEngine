using System;
using System.IO;
using System.Threading;
using Inno.Audio;
using Inno.Audio.Runtime;

namespace Inno.Scripting.Reload.Integration.Tests;

internal sealed class AuditionTestDevice(string marker) : IAudioDevice, IAudioStreamClipDevice, IAudioBlockProcessorDevice
{
    private readonly IAudioDevice m_clock = new MutedAudioDevice();
    private AudioBlockProcessor? m_processor;
    private AudioProcessorConfiguration? m_configuration;

    public AudioCapabilities capabilities
        => m_clock.capabilities with
    {
        supportsExternalDecoders = true,
        externalProcessorBufferFrames = 256
    };

    public uint generation => m_clock.generation;
    public AudioDeviceState state => AudioDeviceState.Offline;
    public double dspTime => m_clock.dspTime;
    public AudioStatistics statistics => m_clock.statistics;

    public AudioClipHandle CreateStreamClip(
        AudioClipDescriptor descriptor,
        Func<AudioStreamReader> open
    ) {
        using AudioStreamReader decoder = open();
        var pcm = new float[256];
        int frames = decoder.ReadAsync(pcm, CancellationToken.None).GetAwaiter().GetResult();
        Span<float> samples = pcm.AsSpan(0, frames * descriptor.channels);
        if (m_processor is { } processor && m_configuration is { } configuration)
        {
            processor.Process(samples, descriptor.channels, descriptor.sampleRate, configuration);
            foreach (float sample in samples)
            {
                if (Math.Abs(sample) > 0.001f)
                {
                    File.WriteAllText(marker, "nonzero filtered PCM");
                    break;
                }
            }
        }
        return m_clock.CreateClip(descriptor, new EmptySource());
    }

    public bool AddBlockProcessor(
        AudioBusHandle bus,
        AudioProcessorConfiguration configuration,
        AudioBlockProcessor processor
    ) {
        m_processor?.Dispose();
        m_processor = processor;
        m_configuration = configuration;
        return true;
    }

    public AudioClipState GetClipState(AudioClipHandle clip) => m_clock.GetClipState(clip);

    public AudioClipHandle CreateClip(
        AudioClipDescriptor descriptor,
        IAudioClipSource source
    ) => m_clock.CreateClip(descriptor, source);

    public bool DestroyClip(AudioClipHandle clip) => m_clock.DestroyClip(clip);

    public AudioDeviceVoiceHandle Play(
        AudioClipHandle clip,
        AudioBusHandle bus,
        AudioPlayOptions options,
        double? scheduledDspTime = null
    ) => m_clock.Play(clip, bus, options, scheduledDspTime);

    public bool Stop(AudioDeviceVoiceHandle voice) => m_clock.Stop(voice);

    public bool Pause(AudioDeviceVoiceHandle voice) => m_clock.Pause(voice);

    public bool Resume(AudioDeviceVoiceHandle voice) => m_clock.Resume(voice);

    public bool Seek(
        AudioDeviceVoiceHandle voice,
        TimeSpan position
    ) => m_clock.Seek(voice, position);

    public bool SetVoiceParameters(
        AudioDeviceVoiceHandle voice,
        AudioVoiceParameters parameters
    ) => m_clock.SetVoiceParameters(voice, parameters);

    public bool TryGetVoiceState(
        AudioDeviceVoiceHandle voice,
        out AudioPlaybackState playbackState
    ) => m_clock.TryGetVoiceState(voice, out playbackState);

    public AudioBusHandle CreateBus(
        AudioBusID id,
        AudioBusHandle parent = default
    ) => m_clock.CreateBus(id, parent);

    public bool DestroyBus(AudioBusHandle bus) => m_clock.DestroyBus(bus);

    public bool SetBusVolume(
        AudioBusHandle bus,
        float volume
    ) => m_clock.SetBusVolume(bus, volume);

    public bool SetBusMuted(
        AudioBusHandle bus,
        bool muted
    ) => m_clock.SetBusMuted(bus, muted);

    public bool SetBusPaused(
        AudioBusHandle bus,
        bool paused
    ) => m_clock.SetBusPaused(bus, paused);

    public bool AddBusProcessor(
        AudioBusHandle bus,
        AudioProcessorConfiguration processor
    ) => m_clock.AddBusProcessor(bus, processor);

    public AudioListenerHandle CreateListener(AudioListenerState state) => m_clock.CreateListener(state);

    public bool SetListener(
        AudioListenerHandle listener,
        AudioListenerState state
    ) => m_clock.SetListener(listener, state);

    public bool DestroyListener(AudioListenerHandle listener) => m_clock.DestroyListener(listener);

    public void Update(float deltaTime) => m_clock.Update(deltaTime);

    public bool TryDequeueCompletion(out AudioDeviceCompletion completion) => m_clock.TryDequeueCompletion(out completion);

    public void Dispose()
    {
        m_processor?.Dispose();
        m_clock.Dispose();
    }

    private sealed class EmptySource : IAudioClipSource
    {
        public string contentHash => string.Empty;
        public long length => 0;

        public Stream OpenRead() => Stream.Null;
    }
}
