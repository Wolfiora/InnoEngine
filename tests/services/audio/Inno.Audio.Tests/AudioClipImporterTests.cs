using System;
using System.Buffers.Binary;
using System.IO;
using System.Reflection;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Audio.Tests;

public sealed class AudioClipImporterTests : IDisposable
{
    private readonly DiagnosticHub m_diagnostics = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly string m_root;
    private readonly string m_assets;
    private readonly string m_library;
    private readonly LogRouter m_logs = new();
    private readonly ModuleHost m_modules;
    private readonly SerializationRegistry m_serialization;
    private readonly TypeCatalog m_types;

    public AudioClipImporterTests()
    {
        m_root = Path.Combine(Path.GetTempPath(), "InnoAudioImporterTests", Guid.NewGuid().ToString("N"));
        m_assets = Path.Combine(m_root, "Assets");
        m_library = Path.Combine(m_root, "Library");
        Directory.CreateDirectory(m_assets);
        m_identityScope = m_identities.EnterScope();
        m_modules = new ModuleHost(new ModuleHostOptions
        {
            catalogSource = new DotNetAssemblyCatalogSource(typeof(AudioClipImporterTests).Assembly)
        });
        _ = Assembly.Load("Inno.Audio.Assets");
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        m_types.Rebuild();
    }

    public void Dispose()
    {
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_identityScope.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public void ImportsWavFlacAndMp3IntoMetadataAndSeparateEncodedArtifacts()
    {
        Write("tone.wav", CreateWav());
        Write("tone.flac", CreateFlac());
        Write("tone.mp3", CreateMp3());
        using AssetLoader loader = CreateLoader();

        AudioClipAsset wav = Load(loader, "tone.wav");
        AudioClipAsset flac = Load(loader, "tone.flac");
        AudioClipAsset mp3 = Load(loader, "tone.mp3");

        Assert.Equal(new AudioCodecID(AudioCodecID.WAV_ID), wav.metadata!.Value.codec);
        Assert.Equal(4, wav.metadata.Value.frameCount);
        Assert.Equal(new AudioCodecID(AudioCodecID.FLAC_ID), flac.metadata!.Value.codec);
        Assert.Equal(48_000, flac.metadata.Value.frameCount);
        Assert.Equal(new AudioCodecID(AudioCodecID.MP3_ID), mp3.metadata!.Value.codec);
        Assert.Equal(1152, mp3.metadata.Value.frameCount);
        AssertSeparateArtifact(loader, wav, CreateWav());
        AssertSeparateArtifact(loader, flac, CreateFlac());
        AssertSeparateArtifact(loader, mp3, CreateMp3());
    }

    [Fact]
    public void CorruptEncodedSourceFailsWithoutCommittingAnAsset()
    {
        Write("broken.wav", [1, 2, 3, 4]);
        using AssetLoader loader = CreateLoader();

        Assert.False(loader.Import(new AssetPath(new AssetSourceID(), "broken.wav")));
        Assert.True(loader.TryGetPersistentID(new AssetPath(new AssetSourceID(), "broken.wav"), out Guid persistentID));
        Assert.False(loader.TryGetArtifact(persistentID, "audio-data", out _));
    }

    private AssetLoader CreateLoader()
        => new(m_types, m_serialization, m_identities, m_diagnostics, m_logs, m_assets, m_library);

    private void Write(
        string path,
        byte[] bytes
    ) => File.WriteAllBytes(Path.Combine(m_assets, path), bytes);

    private static AudioClipAsset Load(
        AssetLoader loader,
        string path
    ) => Assert.IsType<AudioClipAsset>(loader.Load(new AssetPath(new AssetSourceID(), path), typeof(AudioClipAsset)));

    private static void AssertSeparateArtifact(
        AssetLoader loader,
        AudioClipAsset asset,
        byte[] expected
    ) {
        Assert.True(loader.TryGetArtifact(asset.identity.persistentID, "runtime", out AssetArtifactInfo? runtime));
        Assert.True(loader.TryGetArtifact(asset.identity.persistentID, "audio-data", out AssetArtifactInfo? data));
        Assert.NotNull(runtime);
        Assert.NotNull(data);
        Assert.InRange(runtime.length, 1, 127);
        Assert.NotEqual(runtime.outputName, data.outputName);
        using ArtifactLease encoded = loader.AcquireArtifact(asset.identity.persistentID, "audio-data");
        Assert.Equal(expected, encoded.ReadAllBytes());
    }

    private static byte[] CreateWav()
    {
        var bytes = new byte[60];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), 52);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22, 2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24, 4), 48_000);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28, 4), 192_000);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32, 2), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34, 2), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(40, 4), 16);
        return bytes;
    }

    private static byte[] CreateFlac()
    {
        var bytes = new byte[42];
        "fLaC"u8.CopyTo(bytes);
        bytes[4] = 0x80;
        bytes[7] = 34;
        ulong packed = ((ulong)48_000 << 44) | (1UL << 41) | (15UL << 36) | 48_000UL;
        BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(18, 8), packed);
        return bytes;
    }

    private static byte[] CreateMp3()
    {
        var bytes = new byte[417];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 0xFFFB_9000);
        return bytes;
    }
}
