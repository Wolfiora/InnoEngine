using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Audio.MiniAudio;
using Inno.Audio;
using Inno.Core.Execution;
using Inno.Core.Mathematics;

namespace Inno.Adapter.Audio.MiniAudio.Native.Tests;

public sealed class MiniAudioDeviceTests
{
    [Fact]
    public void RetiringOneDeviceRejectsItsHandlesAcrossLiveAndReopenedGraphs()
    {
        var options = new MiniAudioDeviceOptions { noDevice = true };
        using IAudioDevice first = new MiniAudioDevice(options);
        using IAudioDevice second = new MiniAudioDevice(options);
        AudioBusHandle retired = first.CreateBus(AudioBusID.master);
        AudioBusHandle live = second.CreateBus(AudioBusID.master);
        Assert.True(retired.isValid);
        Assert.True(live.isValid);
        Assert.False(second.DestroyBus(retired));

        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.CreateBus(AudioBusID.master));
        using IAudioDevice reopened = new MiniAudioDevice(options);
        AudioBusHandle replacement = reopened.CreateBus(AudioBusID.master);
        Assert.False(reopened.DestroyBus(retired));
        Assert.True(second.DestroyBus(live));
        Assert.True(reopened.DestroyBus(replacement));
    }

    [Fact]
    public void StoppingAnOutstandingDecodeCancelsBeforeReturningBorrowedMemory()
    {
        using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
        IAudioDevice backend = device;
        var cursor = new PendingCursor();
        var descriptor = new AudioClipDescriptor(new AudioCodecID("fixture/pending"), AudioClipLoadMode.Stream, 1, 48_000, 0, 4);
        AudioClipHandle clip = device.CreateStreamClip(descriptor, () => cursor);
        Assert.Equal(AudioClipState.Preparing, backend.GetClipState(clip));
        AudioDeviceVoiceHandle voice = backend.Play(clip, backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID)), new AudioPlayOptions());
        Assert.True(backend.TryGetVoiceState(voice, out AudioPlaybackState state));
        Assert.Equal(AudioPlaybackState.Preparing, state);
        Assert.True(backend.Stop(voice));
        Assert.True(cursor.token.IsCancellationRequested);
        Assert.False(cursor.disposed);
        Assert.Throws<RetirementPendingException>(device.Dispose);
        cursor.completion.SetCanceled();
        device.Dispose();
        Assert.True(cursor.disposed);
    }

    [Fact]
    public void ExternalEffectsProcessKnownSamplesInBusOrderAndRetireWithTheBus()
    {
        using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
        IAudioDevice backend = device;
        AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
        var configuration = new AudioProcessorConfiguration(new AudioProcessorID("fixture.effect"), []);
        var source = new FixtureProcessor(fill: true, () => Assert.Throws<InvalidOperationException>(device.Dispose));
        var half = new FixtureProcessor(fill: false);
        Assert.True(device.AddBlockProcessor(master, configuration, source));
        Assert.True(device.AddBlockProcessor(master, configuration, half));
        var samples = new float[512];

        ((IAudioOfflineRenderer)device).RenderOffline(samples);

        Assert.All(samples, sample => Assert.Equal(0.25f, sample, precision: 5));
        Assert.True(backend.DestroyBus(master));
        Assert.True(source.disposed);
        Assert.True(half.disposed);
    }

    [Fact]
    public void FailedEffectSilencesOnlyItsBlockAndReportsItsIdentity()
    {
        using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true, channels = 1 });
        IAudioDevice backend = device;
        AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
        var configuration = new AudioProcessorConfiguration(new AudioProcessorID("fixture.throw-once"));
        int calls = 0;
        var effect = new FixtureProcessor(fill: true, () =>
        {
            if (++calls == 1) throw new InvalidOperationException("fixture block failed");
        });
        Assert.True(device.AddBlockProcessor(master, configuration, effect));
        var samples = new float[512];
        device.RenderOffline(samples);
        Assert.All(samples[..256], value => Assert.Equal(0f, value));
        Assert.All(samples[256..], value => Assert.Equal(0.5f, value));
        Assert.Contains("fixture.throw-once", backend.statistics.lastProcessorFailure);
    }

    [Fact]
    public void StreamDecoderPreservesShortReadsAndSeeksEachPlaybackIndependently()
    {
        using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true, channels = 1 });
        IAudioDevice backend = device;
        AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
        List<SampleCursor> opened = [];
        var descriptor = new AudioClipDescriptor(new AudioCodecID("fixture/pcm"), AudioClipLoadMode.Stream, 1, 48_000, 1024, 1024);
        AudioClipHandle clip = device.CreateStreamClip(descriptor, () =>
        {
            var cursor = new SampleCursor();
            opened.Add(cursor);
            return cursor;
        });
        Assert.Equal(256, Assert.Single(opened).position);
        AudioDeviceVoiceHandle first = backend.Play(clip, master, new AudioPlayOptions());
        AudioDeviceVoiceHandle second = backend.Play(clip, master, new AudioPlayOptions());
        Assert.True(first.isValid && second.isValid);
        Assert.Equal(2, opened.Count);
        Assert.True(backend.Pause(second));
        var samples = new float[32];
        device.RenderOffline(samples);
        // MiniAudio's pitch resampler primes its two-frame history on each fresh voice.
        Assert.Equal(new float[2], samples[..2]);
        Assert.All(samples[2..], sample => Assert.Equal(0.25f, sample, precision: 5));
        device.RenderOffline(samples);
        Assert.All(samples, sample => Assert.Equal(0.25f, sample, precision: 5));
        Assert.True(backend.Seek(first, TimeSpan.FromSeconds(768d / 48_000)));
        Assert.True(opened[0].disposed);
        Assert.False(opened[1].disposed);
        device.RenderOffline(samples);
        Assert.All(samples[2..], sample => Assert.Equal(0.75f, sample, precision: 5));
        backend.Update(0.02f);
        Assert.True(backend.TryDequeueCompletion(out AudioDeviceCompletion done));
        Assert.Equal(first, done.voice);
        Assert.Equal(AudioCompletionReason.NaturalEnd, done.reason);
        Assert.True(backend.Resume(second));
        device.RenderOffline(samples);
        Assert.All(samples[2..], sample => Assert.Equal(0.25f, sample, precision: 5));
        Assert.True(backend.Stop(second));
        Assert.True(backend.DestroyClip(clip));
        Assert.All(opened, cursor => Assert.True(cursor.disposed));
    }

    [Fact]
    public void NativeAdmissionIncludesUndeliveredCompletionsAndReopensAfterDrain()
    {
        string path = CreateWaveFile(4800);
        try
        {
            using var device = new MiniAudioDevice(new MiniAudioDeviceOptions
            {
                noDevice = true,
                limits = new AudioDeviceLimits(clips: 1, voices: 1, buses: 1)
            });
            IAudioDevice backend = device;
            var descriptor = new AudioClipDescriptor(
                new AudioCodecID(AudioCodecID.WAV_ID),
                AudioClipLoadMode.Decode,
                1,
                48_000,
                4800,
                new FileInfo(path).Length
            );
            var source = new EncodedAudioTestSource(File.ReadAllBytes(path));
            AudioClipHandle clip = backend.CreateClip(descriptor, source);
            WaitForClip(backend, clip);
            AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            Assert.False(backend.CreateClip(descriptor, source).isValid);
            Assert.False(backend.CreateBus(new AudioBusID("extra"), master).isValid);
            for (int iteration = 0; iteration < 32; iteration++)
            {
                AudioDeviceVoiceHandle voice = backend.Play(clip, master, new AudioPlayOptions(loop: true));
                Assert.True(voice.isValid);
                Assert.False(backend.Play(clip, master, new AudioPlayOptions()).isValid);
                Assert.True(backend.Stop(voice));
                Assert.False(backend.Play(clip, master, new AudioPlayOptions()).isValid);
                Assert.True(backend.TryDequeueCompletion(out AudioDeviceCompletion completion));
                Assert.Equal(voice, completion.voice);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void InvalidInputsDoNotAllocateNativeVoicesOrPoisonExistingPlayback()
    {
        string clipPath = CreateWaveFile(4800);
        try
        {
            using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
            IAudioDevice backend = device;
            AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            AudioClipHandle clip = backend.CreateClip(
                new AudioClipDescriptor(
                    new AudioCodecID(AudioCodecID.WAV_ID),
                    AudioClipLoadMode.Decode,
                    1,
                    48_000,
                    4800,
                    new FileInfo(clipPath).Length
                ),
                new EncodedAudioTestSource(File.ReadAllBytes(clipPath))
            );
            WaitForClip(backend, clip);
            Assert.False(backend.Play(clip, master, default).isValid);
            foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1d })
            {
                Assert.False(backend.Play(clip, master, new AudioPlayOptions(), invalid).isValid);
            }
            foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            {
                Assert.False(backend.SetBusVolume(master, invalid));
            }
            Assert.Equal(0, backend.statistics.activeVoices);
            AudioDeviceVoiceHandle voice = backend.Play(clip, master, new AudioPlayOptions(loop: true));
            WaitForVoice(backend, voice);
            Assert.False(backend.SetVoiceParameters(voice, default));
            Assert.True(backend.SetVoiceParameters(voice, new AudioVoiceParameters(0.5f, 1, 0)));
            Assert.True(backend.SetBusVolume(master, 1));
            backend.Update(0.02f);
            Assert.True(backend.TryGetVoiceState(voice, out AudioPlaybackState state));
            Assert.Equal(AudioPlaybackState.Playing, state);
            Assert.True(backend.Stop(voice));
            Assert.True(backend.DestroyClip(clip));
            Assert.True(backend.DestroyBus(master));
        }
        finally
        {
            File.Delete(clipPath);
        }
    }

    [Fact]
    public void HeadlessDeviceAdvancesNativeGraphAndCompletesVoice()
    {
        string clipPath = CreateWaveFile(frameCount: 2400);
        try
        {
            using var device = new MiniAudioDevice(new MiniAudioDeviceOptions
            {
                noDevice = true,
                channels = 2,
                sampleRate = 48_000,
                listenerCount = 2
            });
            IAudioDevice backend = device;
            AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            AudioClipHandle clip = backend.CreateClip(
                new AudioClipDescriptor(
                    new AudioCodecID(AudioCodecID.WAV_ID),
                    AudioClipLoadMode.Decode,
                    1,
                    48_000,
                    2400,
                    new FileInfo(clipPath).Length
                ),
                new EncodedAudioTestSource(File.ReadAllBytes(clipPath))
            );
            WaitForClip(backend, clip);
            AudioListenerHandle listener = backend.CreateListener(
                new AudioListenerState(default(Vector3), new Vector3(0, 0, 1), new Vector3(0, 1, 0), default(Vector3))
            );
            AudioDeviceVoiceHandle voice = backend.Play(
                clip,
                master,
                new AudioPlayOptions(
                    spatial: new AudioSpatialOptions(new Vector3(2f, 0f, 0f), new Vector3(0, 0, 1), default(Vector3))
                ),
                null
            );

            WaitForVoice(backend, voice);
            Assert.Equal(AudioDeviceState.Offline, backend.state);
            Assert.Equal(2, backend.capabilities.maxListeners);
            Assert.True(voice.isValid);
            Assert.True(
                backend.SetListener(
                    listener,
                    new AudioListenerState(new Vector3(1f, 0f, 0f), new Vector3(0, 0, 1), new Vector3(0, 1, 0), default(Vector3))
                )
            );

            backend.Update(0.1f);

            Assert.True(backend.dspTime >= 0.05d);
            Assert.True(backend.TryDequeueCompletion(out AudioDeviceCompletion completion));
            Assert.Equal(voice, completion.voice);
            Assert.Equal(AudioCompletionReason.NaturalEnd, completion.reason);
            Assert.False(backend.TryGetVoiceState(voice, out AudioPlaybackState terminalState));
            Assert.Equal(AudioPlaybackState.Invalid, terminalState);
            Assert.True(backend.DestroyListener(listener));
            Assert.True(backend.DestroyClip(clip));
            Assert.True(backend.DestroyBus(master));
        }
        finally
        {
            File.Delete(clipPath);
        }
    }

    [Fact]
    public void StandardProcessorsAndScheduledControlsUseNativeNodes()
    {
        string clipPath = CreateWaveFile(frameCount: 4800);
        try
        {
            using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
            IAudioDevice backend = device;
            AudioBusHandle master = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            AudioBusHandle effects = backend.CreateBus(new AudioBusID("test.effects"), master);
            foreach (AudioProcessorID processorID in StandardProcessors())
            {
                Assert.True(backend.AddBusProcessor(effects, CreateProcessor(processorID)));
            }

            AudioClipHandle clip = backend.CreateClip(
                new AudioClipDescriptor(
                    new AudioCodecID(AudioCodecID.WAV_ID),
                    AudioClipLoadMode.Stream,
                    1,
                    48_000,
                    4800,
                    new FileInfo(clipPath).Length
                ),
                new EncodedAudioTestSource(File.ReadAllBytes(clipPath))
            );
            WaitForClip(backend, clip);
            AudioDeviceVoiceHandle voice = backend.Play(
                clip,
                effects,
                new AudioPlayOptions(loop: true),
                backend.dspTime + 0.05d
            );

            WaitForVoice(backend, voice);
            Assert.True(backend.TryGetVoiceState(voice, out AudioPlaybackState scheduled));
            Assert.Equal(AudioPlaybackState.Scheduled, scheduled);
            backend.Update(0.06f);
            Assert.True(backend.TryGetVoiceState(voice, out AudioPlaybackState playing));
            Assert.Equal(AudioPlaybackState.Playing, playing);
            Assert.True(backend.Pause(voice));
            Assert.True(backend.Seek(voice, TimeSpan.FromMilliseconds(10)));
            Assert.True(backend.SetVoiceParameters(voice, new AudioVoiceParameters(0.5f, 1.25f, -0.25f)));
            Assert.True(backend.Resume(voice));
            Assert.True(backend.Stop(voice));
            Assert.True(backend.TryDequeueCompletion(out AudioDeviceCompletion completion));
            Assert.Equal(AudioCompletionReason.Stopped, completion.reason);
            Assert.True(backend.DestroyClip(clip));
            Assert.True(backend.DestroyBus(effects));
            Assert.True(backend.DestroyBus(master));
        }
        finally
        {
            File.Delete(clipPath);
        }
    }

    [Fact]
    public void MixerGenerationsCanOverlapUntilOldVoicesReleaseTheirGraph()
    {
        string clipPath = CreateWaveFile(frameCount: 48_000);
        try
        {
            using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
            IAudioDevice backend = device;
            AudioBusHandle oldMaster = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            AudioBusHandle oldMusic = backend.CreateBus(new AudioBusID("test.music"), oldMaster);
            AudioClipHandle clip = backend.CreateClip(
                new AudioClipDescriptor(
                    new AudioCodecID(AudioCodecID.WAV_ID),
                    AudioClipLoadMode.Decode,
                    1,
                    48_000,
                    48_000,
                    new FileInfo(clipPath).Length
                ),
                new EncodedAudioTestSource(File.ReadAllBytes(clipPath))
            );
            WaitForClip(backend, clip);
            AudioDeviceVoiceHandle voice = backend.Play(clip, oldMusic, new AudioPlayOptions(loop: true), null);

            AudioBusHandle newMaster = backend.CreateBus(new AudioBusID(AudioBusID.MASTER_ID));
            AudioBusHandle newMusic = backend.CreateBus(new AudioBusID("test.music"), newMaster);

            Assert.True(newMaster.isValid);
            Assert.True(newMusic.isValid);
            Assert.False(backend.DestroyBus(oldMusic));
            Assert.True(backend.Stop(voice));
            Assert.True(backend.DestroyClip(clip));
            Assert.True(backend.DestroyBus(oldMusic));
            Assert.True(backend.DestroyBus(oldMaster));
            Assert.True(backend.DestroyBus(newMusic));
            Assert.True(backend.DestroyBus(newMaster));
        }
        finally
        {
            File.Delete(clipPath);
        }
    }

    private static void WaitForClip(
        IAudioDevice device,
        AudioClipHandle clip
    ) {
        Assert.True(SpinWait.SpinUntil(() => device.GetClipState(clip) != AudioClipState.Preparing, TimeSpan.FromSeconds(5)));
        Assert.Equal(AudioClipState.Ready, device.GetClipState(clip));
    }

    private static void WaitForVoice(
        IAudioDevice device,
        AudioDeviceVoiceHandle voice
    ) => Assert.True(
        SpinWait.SpinUntil(() => (
            device.TryGetVoiceState(voice, out AudioPlaybackState state)
            && state != AudioPlaybackState.Preparing
        ), TimeSpan.FromSeconds(5))
    );

    private static IEnumerable<AudioProcessorID> StandardProcessors()
    {
        yield return new AudioProcessorID(AudioProcessorID.LOW_PASS_ID);
        yield return new AudioProcessorID(AudioProcessorID.HIGH_PASS_ID);
        yield return new AudioProcessorID(AudioProcessorID.BAND_PASS_ID);
        yield return new AudioProcessorID(AudioProcessorID.NOTCH_ID);
        yield return new AudioProcessorID(AudioProcessorID.PEAK_ID);
        yield return new AudioProcessorID(AudioProcessorID.LOW_SHELF_ID);
        yield return new AudioProcessorID(AudioProcessorID.HIGH_SHELF_ID);
        yield return new AudioProcessorID(AudioProcessorID.DELAY_ID);
    }

    private static AudioProcessorConfiguration CreateProcessor(AudioProcessorID id)
    {
        if (id == new AudioProcessorID(AudioProcessorID.DELAY_ID))
        {
            return new AudioProcessorConfiguration(
                id,
                [
                    new AudioProcessorParameter(new AudioParameterID(AudioParameterID.DELAY_MILLISECONDS_ID), 5f),
                    new AudioProcessorParameter(new AudioParameterID(AudioParameterID.DECAY_ID), 0.2f)
                ]
            );
        }
        return new AudioProcessorConfiguration(
            id,
            [
                new AudioProcessorParameter(new AudioParameterID(AudioParameterID.FREQUENCY_ID), 1000f),
                new AudioProcessorParameter(new AudioParameterID(AudioParameterID.QUALITY_ID), 0.707f),
                new AudioProcessorParameter(new AudioParameterID(AudioParameterID.GAIN_DECIBELS_ID), 2f),
                new AudioProcessorParameter(new AudioParameterID(AudioParameterID.SHELF_SLOPE_ID), 1f)
            ]
        );
    }

    private static string CreateWaveFile(int frameCount)
    {
        string path = Path.Combine(Path.GetTempPath(), $"inno-miniaudio-{Guid.NewGuid():N}.wav");
        const int SAMPLE_RATE = 48_000;
        const short CHANNELS = 1;
        const short BITS_PER_SAMPLE = 16;
        int dataLength = frameCount * CHANNELS * (BITS_PER_SAMPLE / 8);
        using FileStream stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(CHANNELS);
        writer.Write(SAMPLE_RATE);
        writer.Write(SAMPLE_RATE * CHANNELS * (BITS_PER_SAMPLE / 8));
        writer.Write((short)(CHANNELS * (BITS_PER_SAMPLE / 8)));
        writer.Write(BITS_PER_SAMPLE);
        writer.Write("data"u8);
        writer.Write(dataLength);
        for (int frame = 0; frame < frameCount; frame++)
        {
            double phase = 2d * Math.PI * 440d * frame / SAMPLE_RATE;
            writer.Write((short)(Math.Sin(phase) * short.MaxValue * 0.1d));
        }
        return path;
    }

    private sealed class PendingCursor : AudioStreamReader
    {
        public override bool canSeek => false;

        public override ValueTask<int> ReadAsync(
            Memory<float> samples,
            CancellationToken cancellationToken
        ) {
            token = cancellationToken;
            return new ValueTask<int>(completion.Task);
        }

        public override bool Seek(long frame) => false;

        public override void Dispose() => disposed = true;

        internal TaskCompletionSource<int> completion { get; } = new();
        internal CancellationToken token { get; private set; }
        internal bool disposed { get; private set; }
    }

    private sealed class SampleCursor : AudioStreamReader
    {
        public override bool canSeek => true;

        public override ValueTask<int> ReadAsync(
            Memory<float> output,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            Span<float> samples = output.Span;
            ObjectDisposedException.ThrowIf(disposed, this);
            int frames = Math.Min(7, Math.Min(samples.Length, 1024 - position));
            for (int index = 0; index < frames; index++)
            {
                samples[index] = position++ < 512 ? 0.25f : 0.75f;
            }
            return new ValueTask<int>(frames);
        }

        public override bool Seek(long frame)
        {
            position = checked((int)frame);
            return true;
        }

        public override void Dispose() => disposed = true;

        internal int position { get; private set; }
        internal bool disposed { get; private set; }
    }

    private sealed class FixtureProcessor(
        bool fill,
        Action? whileProcessing = null
    ) : AudioBlockProcessor
    {
        public override void Process(
            Span<float> samples,
            int channels,
            int sampleRate,
            AudioProcessorConfiguration configuration
        ) {
            Assert.False(disposed);
            whileProcessing?.Invoke();
            if (fill)
            {
                samples.Fill(0.5f);
                return;
            }
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] *= 0.5f;
            }
        }

        public override void Dispose() => disposed = true;

        internal bool disposed { get; private set; }
    }
}
