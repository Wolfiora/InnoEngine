using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Audio.Runtime;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Audio;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Runtime.Contracts;

using RuntimeAudio = Inno.Audio.Audio;

namespace Inno.Editor.Features.Tests;

public sealed class EditorAudioHostTests : IDisposable
{
    private readonly AudioClipMetadataCodec m_audioClipMetadataCodec = new();

    private readonly FakeArtifactLookup m_artifacts = new();
    private readonly AudioOutput m_output = new();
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
    public void EditAndPreviewSessionsOwnIndependentExecutionScopesAndLifetimes()
    {
        int opened = 0;
        var original = new MutedAudioDevice();
        var replacement = new MutedAudioDevice();
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: () =>
            {
                opened++;
                return original;
            }
        );
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "edit"));
        using IDisposable editExecution = edit.EnterExecutionScope();
        using IDisposable editAudio = host.EnterExecutionScope(edit);
        Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);

        using (RuntimeSession preview = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Preview, "preview")))
        {
            using (host.EnterExecutionScope(preview))
            {
                Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);
            }
            Assert.Equal(1, opened);
            Assert.NotSame(edit.modules.Get<AudioModule>(), preview.modules.Get<AudioModule>());
            preview.modules.Get<AudioModule>().ReplaceDevice(replacement);
            Assert.Equal(AudioDeviceState.Disposed, original.state);
            Assert.Equal(AudioDeviceState.Muted, edit.modules.Get<AudioModule>().deviceState);
            preview.Tick(0.016f);
        }

        using (host.EnterExecutionScope(edit))
        {
            Assert.Equal(AudioDeviceState.Muted, RuntimeAudio.deviceState);
        }
        edit.Tick(0.016f);
        Assert.Equal(AudioDeviceState.Muted, replacement.state);
        edit.Dispose();
        Assert.Equal(AudioDeviceState.Disposed, replacement.state);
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
            () => m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Preview, "mixer-preview-failure"))
        );

        settings.defaultMixer = new AudioMixerAsset { buses = [new AudioMixerBusConfiguration { id = bus.value }] };
        m_engine.types.Rebuild();
        using (host.EnterExecutionScope(edit))
        {
            Assert.Contains(host.CaptureMixerState(edit)!.Value.buses, state => state.id == bus);
        }
    }

    [Fact]
    public void EditDefersAnUncommittedMixerAndRetriesWhenItsContentCommits()
    {
        var mixer = new AudioMixerAsset { mixerTypeId = "unavailable.mixer" };
        var assets = new AssetRuntimeOwner();
        AssetPath path = AssetPath.Project("Pending.knobmix");
        assets.Initialize(mixer, path, string.Empty, default, isMissing: true, version: 0);
        var settings = new AudioProjectSettings { defaultMixer = mixer };
        var bus = new AudioBusID("fixture.committed");
        var lastGood = new AudioBusID("fixture.last-good");
        using var host = new EditorAudioHost(
            m_engine.types,
            m_artifacts,
            m_engine.diagnostics,
            deviceFactory: static () => new MutedAudioDevice(),
            settingsProvider: () => settings
        );
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "pending-mixer-edit"));
        using (host.EnterExecutionScope(edit))
        {
            Assert.True(RuntimeAudio.SetBusVolume(AudioBusID.master, 0.5f));
            Assert.True(
                edit.modules.Get<AudioModule>().ApplyMixer(
                    new AudioMixerAsset { buses = [new AudioMixerBusConfiguration { id = lastGood.value }] }
                )
            );
        }
        Assert.Contains(host.CaptureMixerState(edit)!.Value.buses, state => state.id == lastGood);
        Assert.DoesNotContain(host.CaptureMixerState(edit)!.Value.buses, state => state.id == bus);
        Assert.DoesNotContain(
            m_engine.diagnostics.Capture().SelectMany(static report => report.diagnostics),
            static diagnostic => diagnostic.code == "AUDIO_MIXER_CANDIDATE_FAILED"
        );

        mixer.mixerTypeId = string.Empty;
        mixer.buses = [new AudioMixerBusConfiguration { id = bus.value }];
        assets.Initialize(mixer, path, "committed", default, isMissing: false, version: 1);
        using (host.EnterExecutionScope(edit))
        {
            Assert.Contains(host.CaptureMixerState(edit)!.Value.buses, state => state.id == bus);
            Assert.DoesNotContain(host.CaptureMixerState(edit)!.Value.buses, state => state.id == lastGood);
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
        using RuntimeSession play = m_engine.CreateSession(
            CreateOptions(host, RuntimeSessionKind.Play, "preview-play") with
            {
                createServices = static _ => []
            }
        );
        Assert.Throws<ArgumentException>(() => host.CreateBackend(play));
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

        using (var playResources = new LifetimeScope())
        {
            host.SuspendEditAudio(playResources);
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
    public void WorkerPreviewLeaseIsRevokedBySelectionReimportPlayAndProjectClose()
    {
        string assetsRoot = Directory.CreateDirectory(Path.Combine(m_root, "Assets")).FullName;
        string source = Path.Combine(assetsRoot, "First.previewtone");
        File.WriteAllText(source, "first");
        File.WriteAllText(Path.Combine(assetsRoot, "Second.previewtone"), "second");
        AssetPath first = AssetPath.Project("First.previewtone");
        AssetPath second = AssetPath.Project("Second.previewtone");
        using var identities = new IdentityAllocator();
        using IDisposable scope = identities.EnterScope();
        using var assets = new AssetPipeline(
            m_engine.modules,
            m_engine.types,
            m_engine.serialization,
            identities,
            m_engine.diagnostics,
            m_engine.logs,
            AssetPipelineOptions.Create(assetsRoot, Path.Combine(m_root, "Library")) with { enableFileSystemWatcher = false }
        );
        using var host = new EditorAudioHost(m_engine.types, assets, m_engine.diagnostics, static () => new MutedAudioDevice());
        var worker = new AuditionLease();
        host.AttachAudition(worker);
        using RuntimeSession edit = m_engine.CreateSession(CreateOptions(host, RuntimeSessionKind.Edit, "audition-leases"));
        var context = new EditorContext(m_root, new EditorKeyboardPolicy(KeyModifier.Control, "Super"));
        using var interactions = new EditorInteractionRuntime(
            context,
            m_engine.types,
            m_engine.logs,
            [assets, host, edit, m_engine.serialization],
            moduleIDs: ["audio.inspection"]
        );
        interactions.Start();
        Assert.True(interactions.interactions.TryGetModule(out AudioInspectionModule? inspection));
        Assert.NotNull(inspection);

        IEditorInteractionHost actions = interactions.interactions;
        EditorActionRequest Start(AssetPath path) => actions.CreateRequest("audio/preview-start", path.ToString());
        AudioPreviewState Read()
            => Assert.IsType<AudioPreviewState>(
                actions.CaptureQuery(new EditorQueryRequest("audio/preview-state")).value
            );

        using EditorActionClient inspector = actions.CreateClient();
        using (EditorActionClient client = actions.CreateClient())
        {
            Assert.True(client.Execute(Start(first)).succeeded);
            Guid originalLease = worker.lease;
            Assert.False(inspector.Execute(Start(second)).succeeded);
            Assert.Equal(AudioPlaybackState.Playing, worker.GetState(originalLease));
            Assert.True(client.Execute(Start(second)).succeeded);
            Assert.Equal(AudioPlaybackState.Invalid, worker.GetState(originalLease));
            Assert.Equal(AudioPlaybackState.Playing, Read().state);
        }
        Assert.Equal(Guid.Empty, worker.lease);

        Assert.True(inspector.Execute(Start(first)).succeeded);
        File.WriteAllText(source, "changed source");
        Assert.True(assets.Import(first));
        interactions.Update(new EditorFrame(0.016f, 0.016f, true));
        Assert.Null(Read().path);
        Assert.Equal(AudioPlaybackState.Invalid, Read().state);

        Assert.True(inspector.Execute(Start(first)).succeeded);
        using (var playResources = new LifetimeScope())
        {
            host.SuspendEditAudio(playResources);
            Assert.Equal(AudioPlaybackState.Invalid, Read().state);
            Assert.False(inspector.Execute(Start(first)).succeeded);
        }
        Assert.True(inspector.Execute(Start(first)).succeeded);
        interactions.Dispose();
        Assert.Equal(Guid.Empty, worker.lease);
        host.Dispose();
        Assert.True(worker.disposed);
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

        using (var playResources = new LifetimeScope())
        {
            host.SuspendEditAudio(playResources);
            Assert.False(host.CanPlayPreview(edit));
            Assert.False(host.PlayPreview(edit, clip).isValid);
            Assert.Equal(AudioPlaybackState.Invalid, host.GetPreviewState(edit, preview));
            Assert.Throws<InvalidOperationException>(() => host.SuspendEditAudio(playResources));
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
        createServices = owner => [RuntimeModuleFactory.For<AudioModule>(), m_output, host.CreateBackend(owner), host.CreateContent(owner)]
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

    private sealed class AuditionLease : IEditorAudioAudition
    {
        public string? mixerStatus => null;

        public string? GetBlocker(Guid asset) => null;

        public Guid Play(AudioClipAsset clip) => lease = Guid.NewGuid();

        public bool ApplyMixer(AudioMixerAsset mixer) => false;

        public AudioPlaybackState GetState(Guid value)
            => value != Guid.Empty && value == lease ? AudioPlaybackState.Playing : AudioPlaybackState.Invalid;

        public (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixer() => null;

        public void Stop(Guid value)
        {
            if (value == lease)
            {
                Revoke();
            }
        }

        public void Update() {}

        public void Revoke() => lease = Guid.Empty;

        public bool TryQuiesce()
        {
            Revoke();
            return true;
        }

        public void Dispose()
        {
            Revoke();
            disposed = true;
        }

        internal Guid lease { get; private set; }
        internal bool disposed { get; private set; }
    }
}
