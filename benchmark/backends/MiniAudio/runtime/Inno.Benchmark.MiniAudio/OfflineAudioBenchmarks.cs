using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Attributes;
using Inno.Adapter.Audio.MiniAudio;
using Inno.Audio;
using Inno.Benchmark.Runner;

namespace Inno.Benchmark.MiniAudio;

/// <remarks>
/// BenchmarkDotNet derives its generated measurement runner from this class.
/// </remarks>
[MemoryDiagnoser]
public class OfflineAudioBenchmarks
{
    private const int RATE = 48_000;
    private const int FRAMES = 4800;

    private readonly WaveSource m_source = new();
    private IAudioDevice m_device = null!;
    private AudioClipHandle m_clip;

    [IterationSetup(Target = nameof(DecodeToReady))]
    public void Open() => m_device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true, sampleRate = RATE });

    [Benchmark]
    public void DecodeToReady()
    {
        m_clip = m_device.CreateClip(
            new AudioClipDescriptor(AudioCodecID.wav, AudioClipLoadMode.Decode, 1, RATE, FRAMES, m_source.length),
            m_source
        );
        if (!m_clip.isValid || !SpinWait.SpinUntil(
            () => m_device.GetClipState(m_clip) != AudioClipState.Preparing,
            TimeSpan.FromSeconds(10)
        ) || m_device.GetClipState(m_clip) != AudioClipState.Ready
        ) {
            throw new InvalidDataException("The audio clip did not become ready.");
        }
    }

    [IterationSetup(Target = nameof(MixDry))]
    public void Dry() => PrepareMixer(null);

    [IterationSetup(Target = nameof(MixBiquad))]
    public void Biquad() => PrepareMixer(AudioProcessorID.lowPass);

    [IterationSetup(Target = nameof(MixDelay))]
    public void Delay() => PrepareMixer(AudioProcessorID.delay);

    [IterationSetup(Target = nameof(MixExternal))]
    public void PrepareExternal()
    {
        AudioBusHandle bus = PrepareMixer(null);
        var configuration = new AudioProcessorConfiguration(new AudioProcessorID("benchmark.half"));
        if (!((IAudioBlockProcessorDevice)m_device).AddBlockProcessor(bus, configuration, new HalfVolume()))
        {
            throw new InvalidOperationException("The external effect was rejected.");
        }
    }

    [Benchmark]
    public void MixExternal() => m_device.Update(0.01f);

    [IterationSetup(Target = nameof(StreamFirstBlock))]
    public void PrepareDecoder() => Open();

    [Benchmark]
    public AudioClipHandle StreamFirstBlock()
        => ((IAudioStreamClipDevice)m_device).CreateStreamClip(
            new AudioClipDescriptor(new AudioCodecID("benchmark/pcm"), AudioClipLoadMode.Stream, 1, RATE, FRAMES, m_source.length),
            () => new WaveCursor(m_source.OpenRead())
        );

    [Benchmark]
    public void MixDry() => m_device.Update(0.01f);

    [Benchmark]
    public void MixBiquad() => m_device.Update(0.01f);

    [Benchmark]
    public void MixDelay() => m_device.Update(0.01f);

    [IterationCleanup]
    public void Close() => m_device.Dispose();

    internal static void MeasureProbe(ProbeReport report)
    {
        using var device = new MiniAudioDevice(new MiniAudioDeviceOptions { sampleRate = 48_000 });
        IAudioDevice backend = device;
        AudioBusHandle master = backend.CreateBus(AudioBusID.master);
        var counter = new FrameCounter();
        var configuration = new AudioProcessorConfiguration(new AudioProcessorID("benchmark.buffer"));
        if (device.state != AudioDeviceState.Ready || !device.AddBlockProcessor(master, configuration, counter))
        {
            throw new InvalidOperationException("Measuring the processor queue requires an active output device.");
        }
        int rate = device.capabilities.sampleRate;
        backend.Update(0);
        long first = counter.frames;
        report.Row("output sample rate (Hz)", rate);
        report.Row("first fill (frames)", first);
        double start = device.dspTime;
        Thread.Sleep(15);
        backend.Update(0);
        long refill = counter.frames - first;
        report.Row("output clock advance (frames)", (long)Math.Round((device.dspTime - start) * rate));
        report.Row("second fill (frames)", refill);
        // Each device pump fills the writable part of the ring. The second fill measures its newly freed space.
        report.Row("queued before second fill (frames)", first - refill);
        report.Row("queued before second fill (microseconds)", (first - refill) * 1_000_000L / rate);
        report.Row("underrun before stall (frames)", device.statistics.processorUnderrunFrames);
        Thread.Sleep(180);
        backend.Update(0);
        report.Row("underrun after stall (frames)", device.statistics.processorUnderrunFrames);
    }

    private AudioBusHandle PrepareMixer(AudioProcessorID? processor)
    {
        Open();
        DecodeToReady();
        AudioBusHandle bus = m_device.CreateBus(AudioBusID.master);
        if (!bus.isValid || (processor is { } id && !m_device.AddBusProcessor(bus, new AudioProcessorConfiguration(id))))
        {
            throw new InvalidOperationException("Failed to create offline mixer graph.");
        }
        if (!m_device.Play(m_clip, bus, new AudioPlayOptions(loop: true)).isValid)
        {
            throw new InvalidOperationException("Failed to start the PCM source.");
        }
        m_device.Update(0.01f);
        return bus;
    }

    private sealed class FrameCounter : AudioBlockProcessor
    {
        public override void Process(
            Span<float> samples,
            int channels,
            int sampleRate,
            AudioProcessorConfiguration configuration
        ) => frames += samples.Length / channels;

        internal long frames { get; private set; }
    }

    private sealed class HalfVolume : AudioBlockProcessor
    {
        public override void Process(
            Span<float> samples,
            int channels,
            int sampleRate,
            AudioProcessorConfiguration configuration
        ) {
            for (int index = 0; index < samples.Length; index++)
            {
                samples[index] *= 0.5f;
            }
        }
    }

    private sealed class WaveCursor : AudioStreamReader
    {
        private readonly BinaryReader m_pcm;

        internal WaveCursor(Stream source)
        {
            m_pcm = new BinaryReader(source);
            source.Position = 44;
        }

        public override bool canSeek => true;

        public override bool Seek(long frame)
        {
            m_pcm.BaseStream.Position = 44 + frame * sizeof(short);
            return true;
        }

        public override ValueTask<int> ReadAsync(
            Memory<float> output,
            CancellationToken cancellationToken
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            Span<float> samples = output.Span;
            int count = (int)Math.Min(samples.Length, (m_pcm.BaseStream.Length - m_pcm.BaseStream.Position) / sizeof(short));
            for (int index = 0; index < count; index++)
            {
                samples[index] = m_pcm.ReadInt16() / 32768f;
            }
            return new ValueTask<int>(count);
        }

        public override void Dispose() => m_pcm.Dispose();
    }

    private sealed class WaveSource : IAudioClipSource
    {
        private readonly byte[] m_bytes;

        internal WaveSource()
        {
            using var memory = new MemoryStream();
            using var writer = new BinaryWriter(memory);
            writer.Write("RIFF"u8);
            writer.Write(36 + FRAMES * 2);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(RATE);
            writer.Write(RATE * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(FRAMES * 2);
            for (int i = 0; i < FRAMES; i++)
            {
                writer.Write((short)(10_000 * Math.Sin(i * Math.Tau * 440 / RATE)));
            }
            m_bytes = memory.ToArray();
            this.contentHash = Convert.ToHexString(SHA256.HashData(m_bytes));
        }

        public string contentHash { get; }
        public long length => m_bytes.Length;

        public Stream OpenRead() => new MemoryStream(m_bytes, writable: false);
    }
}
