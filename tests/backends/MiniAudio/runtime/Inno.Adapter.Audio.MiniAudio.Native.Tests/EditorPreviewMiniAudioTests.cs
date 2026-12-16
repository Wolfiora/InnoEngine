using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Xunit;
using Inno.Adapter.Audio.MiniAudio;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Logging;
using Inno.Editor.Audio;
using Inno.Runtime;
using Inno.Runtime.Contracts;

using RuntimeAudio = Inno.Audio.Audio;

namespace Inno.Adapter.Audio.MiniAudio.Native.Tests;

public sealed class EditorPreviewMiniAudioTests
{
    [Fact]
    public void EditAndPreviewMixIndependentlyOnOneSharedOutput()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoPreviewMiniAudio", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        RunPreviewAudioTest(root);
        Directory.Delete(root, recursive: true);
    }

    private static void RunPreviewAudioTest(string root)
    {
        using EngineHost engine = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(EditorPreviewMiniAudioTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        var output = new AudioOutput();
        var artifacts = new AudioArtifactLookup();
        List<MiniAudioDevice> devices = [];
        using var audio = new EditorAudioHost(
            engine.types,
            artifacts,
            engine.diagnostics,
            deviceFactory: () =>
            {
                var device = new MiniAudioDevice(new MiniAudioDeviceOptions { noDevice = true });
                devices.Add(device);
                return device;
            },
            allowMutedDeviceFallback: false
        );
        using RuntimeSession edit = engine.CreateSession(CreateOptions(audio, output, root, RuntimeSessionKind.Edit, "edit"));
        using RuntimeSession preview = engine.CreateSession(CreateOptions(audio, output, root, RuntimeSessionKind.Preview, "preview"));
        Assert.Single(devices);
        Assert.NotSame(edit.modules, preview.modules);
        Assert.True(edit.modules.TryGet(out AudioModule? editAudio));
        Assert.True(preview.modules.TryGet(out AudioModule? previewAudio));
        Assert.NotSame(editAudio, previewAudio);
        Assert.Equal(AudioDeviceState.Offline, editAudio!.deviceState);
        Assert.Equal(AudioDeviceState.Offline, previewAudio!.deviceState);

        AudioClipAsset clip = CreateClip(root, artifacts);
        AudioVoiceHandle editVoice;
        AudioVoiceHandle previewVoice;
        using (audio.EnterExecutionScope(edit))
        {
            Assert.True(RuntimeAudio.SetBusVolume(AudioBusID.master, 1f));
            editVoice = RuntimeAudio.Play(clip, new AudioPlayOptions(loop: true));
        }
        using (audio.EnterExecutionScope(preview))
        {
            Assert.True(RuntimeAudio.SetBusVolume(AudioBusID.master, 0.25f));
            previewVoice = RuntimeAudio.Play(clip, new AudioPlayOptions(loop: true));
        }
        Assert.True(editVoice.isValid);
        Assert.True(previewVoice.isValid);

        float MeasurePeak()
        {
            var samples = new float[4096];
            float peak = 0f;
            for (int attempt = 0; attempt < 32 && peak == 0f; attempt++)
            {
                edit.Tick(0f);
                preview.Tick(0f);
                Thread.Sleep(2);
                editAudio.RenderOffline(samples);
                peak = Math.Max(peak, Peak(samples));
            }
            return peak;
        }

        float editPeak;
        float previewPeak;
        using (previewAudio.SuspendOutput())
        {
            editPeak = MeasurePeak();
        }
        using (editAudio.SuspendOutput())
        {
            previewPeak = MeasurePeak();
        }
        Assert.True(editPeak > 0.01f, $"Edit MiniAudio output was silent: {editPeak}.");
        Assert.True(previewPeak > 0.001f, $"Preview MiniAudio output was silent: {previewPeak}.");
        Assert.True(previewPeak < editPeak * 0.5f, $"Preview gain leaked into Edit: edit={editPeak}, preview={previewPeak}.");
    }

    private static RuntimeSessionOptions CreateOptions(
        EditorAudioHost audio,
        AudioOutput output,
        string root,
        RuntimeSessionKind kind,
        string name
    ) => new()
    {
        kind = kind,
        applicationID = "tests.preview.audio." + name,
        createLogSink = _ => new FileLogSink(Path.Combine(root, name, "Logs")),
        jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
        createServices = (
            session,
            _
        ) => [
            RuntimeModuleFactory.For<AudioModule>(),
            output,
            audio.CreateBackend(session),
            audio.CreateContent(session)
        ]
    };

    private static AudioClipAsset CreateClip(
        string root,
        AudioArtifactLookup artifacts
    ) {
        var audioClipMetadataCodec = new AudioClipMetadataCodec();

        const int FRAME_COUNT = 4800;
        const int SAMPLE_RATE = 48_000;
        byte[] wave = CreateWave(FRAME_COUNT, SAMPLE_RATE);
        var clip = new AudioClipAsset();
        new AssetRuntimeOwner().Initialize(
            clip,
            AssetPath.Project("Audio/Preview.wav"),
            "PREVIEW",
            audioClipMetadataCodec.Encode(
                new AudioClipMetadata(AudioCodecID.wav, 1, SAMPLE_RATE, FRAME_COUNT, wave.Length)
            ),
            isMissing: false,
            version: 1
        );
        string path = Path.Combine(root, "Preview.wav");
        File.WriteAllBytes(path, wave);
        artifacts.Add(clip.identity.persistentID, path, wave);
        return clip;
    }

    private static byte[] CreateWave(
        int frameCount,
        int sampleRate
    ) {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        int dataLength = frameCount * sizeof(short);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataLength);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * sizeof(short));
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataLength);
        for (int frame = 0; frame < frameCount; frame++)
        {
            double phase = 2d * Math.PI * 440d * frame / sampleRate;
            writer.Write((short)(Math.Sin(phase) * short.MaxValue * 0.1d));
        }
        return stream.ToArray();
    }

    private static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0f;
        foreach (float sample in samples)
        {
            peak = Math.Max(peak, Math.Abs(sample));
        }
        return peak;
    }

    private sealed class AudioArtifactLookup : IAssetArtifactLookup
    {
        private readonly ArtifactRetention m_retention = new();
        private readonly Dictionary<Guid, (AssetArtifactInfo info, string path)> m_artifacts = [];

        public ArtifactLease AcquireArtifact(
            Guid persistentID,
            string outputName
        ) => m_retention.Retain(m_artifacts[persistentID].info, () => File.OpenRead(m_artifacts[persistentID].path));

        public bool TryGetArtifact(
            Guid persistentID,
            string outputName,
            out AssetArtifactInfo? artifact
        ) {
            if (outputName == "audio-data" && m_artifacts.TryGetValue(persistentID, out var found))
            {
                artifact = found.info;
                return true;
            }
            artifact = null;
            return false;
        }

        internal void Add(
            Guid id,
            string path,
            byte[] wave
        ) {
            string hash = Convert.ToHexString(SHA256.HashData(wave));
            m_artifacts.Add(id, (new AssetArtifactInfo(new AssetArtifactKey(hash), "audio-data", hash, wave.Length), path));
        }
    }
}
