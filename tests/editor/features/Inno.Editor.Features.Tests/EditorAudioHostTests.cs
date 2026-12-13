using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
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

namespace Inno.Editor.Features.Tests;

public sealed class EditorAudioHostTests : IDisposable
{
    private readonly AudioClipMetadataCodec m_audioClipMetadataCodec = new();

    private readonly FakeArtifactLookup m_artifacts = new();
    private readonly EngineHost m_engine;
    private readonly string m_root;

    public EditorAudioHostTests()
    {
        m_root = Path.Combine(Path.GetTempPath(), "InnoEditorAudioTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(m_root);
        m_engine = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(EditorAudioHostTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
    }

    public void Dispose()
    {
        m_engine.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public void EditAndPlaySessionsOwnIndependentExecutionScopesAndLifetimes()
    {
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => new MutedAudioDevice()
        );
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "edit"));
        using IDisposable editExecution = edit.EnterExecutionScope();
        using IDisposable editAudio = host.EnterExecutionScope(edit);
        Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);

        using (RuntimeSession play = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Play, "play")))
        {
            using IDisposable playExecution = play.EnterExecutionScope();
            Assert.Throws<InvalidOperationException>(() => _ = RuntimeAudio.deviceState);
            using (host.EnterExecutionScope(play))
            {
                Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);
            }
            play.Tick(0.016f);
        }

        using (host.EnterExecutionScope(edit))
        {
            Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);
        }
        edit.Tick(0.016f);
    }

    [Fact]
    public void RequiredAudioDeviceFailureRejectsSessionStartup()
    {
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => throw new InvalidOperationException("offline audio backend unavailable."),
            allowMutedDeviceFallback: false
        );

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "offline-failure"))
        );

        Assert.Equal("offline audio backend unavailable.", exception.Message);
    }

    [Fact]
    public void EditRecoversTheConfiguredMixerAfterCatalogPublication()
    {
        var settings = new AudioProjectSettings { defaultMixer = new AudioMixerAsset { mixerTypeId = "unavailable.mixer" } };
        var bus = new AudioBusID("fixture.recovered");
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => new MutedAudioDevice(),
            settingsProvider: () => settings
        );
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "mixer-edit"));
        Assert.DoesNotContain(host.CaptureMixerState(edit)!.Value.buses, state => state.id == bus);

        Assert.Throws<InvalidOperationException>(
            () => m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Play, "mixer-play-failure"))
        );

        settings.defaultMixer = new AudioMixerAsset { buses = [new AudioMixerBusConfiguration { id = bus.value }] };
        m_engine.types.Rebuild();
        using (host.EnterExecutionScope(edit))
        {
            Assert.Contains(host.CaptureMixerState(edit)!.Value.buses, state => state.id == bus);
        }
    }

    [Fact]
    public void ReplacingPreviewAndEnteringPlayRetireOnlyTheOwnedPreview()
    {
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => new MutedAudioDevice()
        );
        using RuntimeSession edit = m_engine.CreateSession(
            CreateOptions(host, RuntimeSessionKind.Edit, "preview-edit")
        );
        AudioClipAsset clip = CreateClip();
        AudioVoiceHandle editVoice;
        using (host.EnterExecutionScope(edit))
        {
            editVoice = RuntimeAudio.Play(clip, new AudioPlayOptions(loop: true));
        }

        AudioVoiceHandle voice = host.PlayPreview(edit, clip);
        Assert.True(voice.isValid);
        edit.Tick(0f);
        AudioVoiceHandle replacement = host.PlayPreview(edit, clip);
        Assert.True(replacement.isValid);
        Assert.NotEqual(replacement, voice);
        Assert.False(host.StopPreview(edit, voice));
        Assert.False(host.StopPreview(edit, editVoice));
        Assert.Equal(AudioPlaybackState.Invalid, host.GetPreviewState(edit, voice));
        Assert.Equal(AudioPlaybackState.Preparing, host.GetPreviewState(edit, replacement));

        using (RuntimeSession play = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Play, "preview-play")))
        {
            edit.Tick(0f);
            Assert.False(host.CanPlayPreview(edit));
            Assert.False(host.PlayPreview(edit, clip).isValid);
            Assert.Equal(AudioPlaybackState.Invalid, host.GetPreviewState(edit, replacement));
            Assert.Throws<ArgumentException>(() => host.PlayPreview(play, clip));
        }

        using (host.EnterExecutionScope(edit))
        {
            Assert.True(RuntimeAudio.TryGetVoiceState(editVoice, out AudioPlaybackState state));
            Assert.Equal(AudioPlaybackState.Playing, state);
        }
        Assert.True(host.CanPlayPreview(edit));
        AudioVoiceHandle newVoice = host.PlayPreview(edit, clip);
        Assert.True(host.StopPreview(edit, newVoice));
        Assert.False(host.StopPreview(edit, newVoice));
    }

    [Fact]
    public void PlayWorkerLeaseRetiresPreviewUntilTheWorkerExits()
    {
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => new MutedAudioDevice()
        );
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "worker-edit"));
        AudioClipAsset clip = CreateClip();
        AudioVoiceHandle preview = host.PlayPreview(edit, clip);
        Assert.True(preview.isValid);

        using (host.SuspendForPlayWorker())
        {
            Assert.False(host.CanPlayPreview(edit));
            Assert.False(host.PlayPreview(edit, clip).isValid);
            Assert.Equal(AudioPlaybackState.Invalid, host.GetPreviewState(edit, preview));
            Assert.Throws<InvalidOperationException>(() => host.SuspendForPlayWorker());
        }

        Assert.True(host.PlayPreview(edit, clip).isValid);
    }

    private RuntimeSessionOptions CreateOptions(
        IEditorAudioHost host,
        RuntimeSessionKind kind,
        string name
    ) => new()
    {
        kind = kind,
        applicationID = name,
        createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(m_root, "Persistent", name), "Logs")),
        jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
        createSubsystems = owner => [host.BindRuntimeSubsystem(owner)]
    };

    private AudioClipAsset CreateClip()
    {
        var clip = new AudioClipAsset();
        byte[] payload = m_audioClipMetadataCodec.Encode(
            new AudioClipMetadata(AudioCodecID.wav, 1, 48_000, 480_000, 128)
        );
        new AssetRuntimeOwner().Initialize(
            clip,
            AssetPath.Project("Audio/Preview.wav"),
            "TEST",
            payload,
            isMissing: false,
            version: 1
        );
        string path = Path.Combine(m_root, "preview.wav");
        File.WriteAllBytes(path, new byte[128]);
        m_artifacts.Add(clip.identity.persistentID, path);
        return clip;
    }

    private sealed class FakeArtifactLookup : IAssetArtifactLookup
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
            if (outputName == "audio-data" && m_artifacts.TryGetValue(persistentID, out (AssetArtifactInfo info, string path) found))
            {
                artifact = found.info;
                return true;
            }
            artifact = null;
            return false;
        }

        internal void Add(
            Guid id,
            string path
        ) => m_artifacts.Add(
            id,
            (new AssetArtifactInfo(new AssetArtifactKey(new string('A', 64)), "audio-data", "TEST", 128), path)
        );
    }
}
