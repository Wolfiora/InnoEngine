using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Inno.Assets;
using Inno.Core.IO;
using Inno.Core.Serialization;

using IOFile = System.IO.File;

namespace Inno.Assets.Pipeline;

internal sealed class AssetArtifactStore
{
    private const int SHA256_HEX_LENGTH = 64;
    private const int PROJECTION_BUFFER_SIZE = 64 * 1024;
    private readonly PathBoundary m_paths = new();
    private readonly AtomicFile m_atomicFile = new();
    private readonly AtomicDirectory m_atomicDirectory = new();

    private readonly string m_root;
    private readonly string m_stagingRoot;
    private readonly SerializationRegistry m_serialization;

    internal AssetArtifactStore(
        string libraryRoot,
        SerializationRegistry serialization
    ) {
        ArgumentNullException.ThrowIfNull(serialization);
        m_serialization = serialization;
        m_root = Path.Combine(libraryRoot, "Artifacts");
        m_stagingRoot = Path.Combine(m_root, ".staging");
        Directory.CreateDirectory(m_root);
        Directory.CreateDirectory(m_stagingRoot);
    }

    internal string root => m_root;

    internal AssetArtifactKey Commit(
        string inputFingerprint,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> outputs,
        IReadOnlySet<string>? authoringOutputs = null,
        SerializationGeneration? serialization = null
    ) {
        if (outputs.Count == 0)
        {
            throw new InvalidOperationException("An artifact bundle requires at least one output.");
        }

        AssetArtifactKey key = ComputeKey(inputFingerprint, outputs, authoringOutputs);
        string finalPath = GetBundlePath(key);
        if (Directory.Exists(finalPath))
        {
            return key;
        }

        string stagingPath = Path.Combine(m_stagingRoot, Guid.NewGuid().ToString("N"));
        string outputRoot = Path.Combine(stagingPath, "outputs");
        Directory.CreateDirectory(outputRoot);
        try
        {
            AssetArtifactOutputData[] entries = outputs
                .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                .Select((
                    pair,
                    index
                ) => WriteOutput(
                    outputRoot,
                    pair.Key,
                    pair.Value,
                    index,
                    authoringOutputs?.Contains(pair.Key) == true ? AssetDeploymentScope.AuthoringOnly : AssetDeploymentScope.Runtime
                ))
                .ToArray();
            Publish(stagingPath, key, entries, serialization);
            return key;
        }
        catch
        {
            if (Directory.Exists(stagingPath))
            {
                Directory.Delete(stagingPath, recursive: true);
            }
            throw;
        }
    }

    internal bool TryGet(
        AssetArtifactKey key,
        string outputName,
        out AssetArtifactInfo? artifact
    ) => TryGet(key, outputName, serialization: null, out artifact);

    internal bool TryGet(
        AssetArtifactKey key,
        string outputName,
        SerializationGeneration? serialization,
        out AssetArtifactInfo? artifact
    ) => TryResolveOutput(key, outputName, serialization, out artifact, out _);

    internal bool TryResolveOutput(
        AssetArtifactKey key,
        string outputName,
        SerializationGeneration? serialization,
        out AssetArtifactInfo? artifact,
        out string? path
    ) {
        artifact = null;
        path = null;
        if (key.isEmpty || string.IsNullOrWhiteSpace(outputName))
        {
            return false;
        }
        AssetArtifactManifest? manifest = ReadManifest(key, serialization);
        AssetArtifactOutputData output = manifest?.outputs.FirstOrDefault(value =>
            string.Equals(value.name, outputName, StringComparison.Ordinal)) ?? default;
        if (string.IsNullOrEmpty(output.fileName))
        {
            return false;
        }
        string candidate = m_paths.Resolve(Path.Combine(GetBundlePath(key), "outputs"), output.fileName);
        if (!IOFile.Exists(candidate))
        {
            return false;
        }
        if (new FileInfo(candidate).Length != output.length)
        {
            throw new InvalidDataException($"Artifact '{key}/{output.name}' has an invalid output length.");
        }
        artifact = new AssetArtifactInfo(key, output.name, output.contentHash, output.length);
        path = candidate;
        return true;
    }

    internal byte[] Read(
        AssetArtifactKey key,
        string outputName
    ) => TryResolveOutput(key, outputName, serialization: null, out AssetArtifactInfo? artifact, out string? path)
         && artifact is not null && path is not null
         ? ReadOutputBytes(artifact, path)
         : [];

    internal int Collect(
        ArtifactDirectory[] bundles,
        IReadOnlySet<string> reachableKeys,
        TimeSpan gracePeriod,
        long maximumSizeBytes
    ) {
        DateTime cutoff = DateTime.UtcNow - (gracePeriod < TimeSpan.Zero ? TimeSpan.Zero : gracePeriod);
        long totalSize = bundles.Sum(static bundle => bundle.size);
        int removed = 0;
        foreach (ArtifactDirectory bundle in bundles
            .Where(bundle => !reachableKeys.Contains(bundle.key))
            .OrderBy(static bundle => bundle.lastWriteUtc)
        ) {
            bool exceededLimit = maximumSizeBytes > 0 && totalSize > maximumSizeBytes;
            if (!exceededLimit && bundle.lastWriteUtc > cutoff)
            {
                continue;
            }
            try
            {
                // A background inventory can precede a rebuild of the same content key.
                if (Directory.GetLastWriteTimeUtc(bundle.path) != bundle.lastWriteUtc)
                {
                    continue;
                }
                Directory.Delete(bundle.path, recursive: true);
                totalSize -= bundle.size;
                removed++;
            }
            catch (IOException)
            {
                // A concurrent reader may temporarily retain a platform file handle.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only cache entries are retried by a later idle collection.
            }
        }
        return removed;
    }

    internal AssetArtifactKey ExportRuntime(
        AssetArtifactKey key,
        AssetArtifactStore destination,
        SerializationGeneration? serialization,
        CancellationToken cancellationToken
    ) {
        AssetArtifactManifest manifest = ReadManifest(key, serialization)
                                         ?? throw new InvalidDataException($"Artifact bundle '{key}' has no manifest.");
        AssetArtifactOutputData[] outputs = manifest.outputs
            .Where(static output => output.deploymentScope != AssetDeploymentScope.AuthoringOnly)
            .OrderBy(static output => output.name, StringComparer.Ordinal)
            .ToArray();
        if (outputs.Length == 0)
        {
            throw new InvalidOperationException("An artifact bundle requires at least one runtime output.");
        }

        string source = Path.Combine(GetBundlePath(key), "outputs");
        string staging = Path.Combine(destination.m_stagingRoot, Guid.NewGuid().ToString("N"));
        string target = Path.Combine(staging, "outputs");
        byte[] buffer = ArrayPool<byte>.Shared.Rent(PROJECTION_BUFFER_SIZE);
        try
        {
            Directory.CreateDirectory(target);
            using IncrementalHash bundle = BeginKey("Inno.RuntimeProjection:" + key.value);
            using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (int index = 0; index < outputs.Length; index++)
            {
                AssetArtifactOutputData output = outputs[index];
                string fileName = index.ToString("D4") + ".bin";
                Append(bundle, output.name);
                Append(bundle, "runtime");
                using var input = new FileStream(
                    m_paths.Resolve(source, output.fileName),
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read
                );
                using var copy = new FileStream(Path.Combine(target, fileName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                long remaining = output.length;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Span<byte> chunk = buffer.AsSpan(0, (int)Math.Min(remaining, PROJECTION_BUFFER_SIZE));
                    int read = input.Read(chunk);
                    if (read == 0)
                    {
                        break;
                    }
                    chunk = chunk[..read];
                    digest.AppendData(chunk);
                    bundle.AppendData(chunk);
                    copy.Write(chunk);
                    remaining -= read;
                }
                if (remaining != 0 || input.ReadByte() != -1 || Convert.ToHexString(digest.GetHashAndReset()) != output.contentHash)
                {
                    throw new InvalidDataException($"Artifact '{key}/{output.name}' failed integrity validation.");
                }
                output.fileName = fileName;
                outputs[index] = output;
            }
            cancellationToken.ThrowIfCancellationRequested();
            var projectedKey = new AssetArtifactKey(Convert.ToHexString(bundle.GetHashAndReset()));
            destination.Publish(staging, projectedKey, outputs, serialization);
            return projectedKey;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: true);
            }
        }
    }

    internal static Func<Stream> CreateReadFactory(
        AssetArtifactInfo artifact,
        string path
    ) => () =>
    {
        var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (input.Length != artifact.length
                || Convert.ToHexString(SHA256.HashData(input)) != artifact.contentHash
            ) {
                throw new InvalidDataException($"Artifact '{artifact.key}/{artifact.outputName}' failed integrity validation.");
            }
            input.Position = 0;
            return input;
        }
        catch
        {
            input.Dispose();
            throw;
        }
    };

    private void Publish(
        string stagingPath,
        AssetArtifactKey key,
        AssetArtifactOutputData[] entries,
        SerializationGeneration? serialization
    ) {
        var manifest = new AssetArtifactManifest
        {
            key = key.value,
            outputs = entries
        };
        m_atomicFile.WriteAllBytes(
            Path.Combine(stagingPath, "manifest"),
            serialization is null ? m_serialization.Serialize(manifest) : serialization.Serialize(manifest)
        );
        string finalPath = GetBundlePath(key);
        Directory.CreateDirectory(Path.GetDirectoryName(finalPath)!);
        try
        {
            m_atomicDirectory.Publish(stagingPath, finalPath);
        }
        catch (IOException) when (Directory.Exists(finalPath))
        {
            Directory.Delete(stagingPath, recursive: true);
        }
    }

    private AssetArtifactManifest? ReadManifest(
        AssetArtifactKey key,
        SerializationGeneration? serialization
    ) {
        string path = Path.Combine(GetBundlePath(key), "manifest");
        if (!IOFile.Exists(path))
        {
            return null;
        }
        try
        {
            byte[] bytes = IOFile.ReadAllBytes(path);
            AssetArtifactManifest manifest = serialization is null
                                             ? m_serialization.Deserialize<AssetArtifactManifest>(bytes)
                                             : serialization.Deserialize<AssetArtifactManifest>(bytes);
            if (!string.Equals(manifest.key, key.value, StringComparison.Ordinal)
                || manifest.outputs.Length == 0
                || manifest.outputs.Any(static output => (
                    string.IsNullOrWhiteSpace(output.name)
                    || string.IsNullOrWhiteSpace(output.fileName)
                    || output.fileName is "." or ".."
                    || output.fileName.IndexOfAny(['/', '\\', ':']) >= 0
                    || !IsContentHash(output.contentHash)
                    || output.length < 0 || !Enum.IsDefined(output.deploymentScope)
                ))
            ) {
                throw new InvalidDataException($"Artifact bundle '{key}' has an invalid manifest contract.");
            }
            if (manifest.outputs.Select(static output => output.name).Distinct(StringComparer.Ordinal).Count() != manifest.outputs.Length
                || manifest.outputs
                    .Select(static output => output.fileName)
                    .Distinct(StringComparer.Ordinal)
                    .Count() != manifest.outputs.Length
            ) {
                throw new InvalidDataException($"Artifact bundle '{key}' contains duplicate output identities.");
            }
            return manifest;
        }
        catch (Exception exception) when (exception is IOException
                                          or InvalidDataException
                                          or InvalidOperationException
                                          or ArgumentException)
        {
            throw new InvalidDataException(
                $"Artifact bundle '{key}' has a corrupt current-format manifest.",
                exception
            );
        }
    }

    internal ArtifactDirectory[] EnumerateBundles(bool measureSize)
    {
        List<ArtifactDirectory> result = [];
        foreach (string firstLevel in Directory.EnumerateDirectories(m_root))
        {
            if (string.Equals(Path.GetFileName(firstLevel), ".staging", StringComparison.Ordinal))
            {
                continue;
            }
            foreach (string secondLevel in Directory.EnumerateDirectories(firstLevel))
            {
                foreach (string bundlePath in Directory.EnumerateDirectories(secondLevel))
                {
                    string key = Path.GetFileName(bundlePath).ToUpperInvariant();
                    if (key.Length != SHA256_HEX_LENGTH)
                    {
                        continue;
                    }
                    var directory = new DirectoryInfo(bundlePath);
                    DateTime lastWrite = directory.LastWriteTimeUtc;
                    long size = measureSize
                        ? directory.EnumerateFiles("*", SearchOption.AllDirectories).Sum(static file => file.Length)
                        : 0;
                    result.Add(new ArtifactDirectory(key, bundlePath, lastWrite, size));
                }
            }
        }
        return result.ToArray();
    }

    private string GetBundlePath(AssetArtifactKey key)
    {
        string value = key.value;
        if (key.isEmpty)
        {
            throw new ArgumentException("Artifact keys must contain a SHA-256 value.", nameof(key));
        }
        return Path.Combine(m_root, value[..2].ToLowerInvariant(), value[2..4].ToLowerInvariant(), value);
    }

    private static AssetArtifactKey ComputeKey(
        string inputFingerprint,
        IReadOnlyDictionary<string, ReadOnlyMemory<byte>> outputs,
        IReadOnlySet<string>? authoringOutputs
    ) {
        using IncrementalHash hash = BeginKey(inputFingerprint);
        foreach (KeyValuePair<string, ReadOnlyMemory<byte>> output in outputs
            .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
        ) {
            Append(hash, output.Key);
            Append(hash, authoringOutputs?.Contains(output.Key) == true ? "authoring" : "runtime");
            hash.AppendData(output.Value.Span);
        }
        return new AssetArtifactKey(Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static IncrementalHash BeginKey(string inputFingerprint)
    {
        IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, "Inno.AssetArtifact");
        Append(hash, inputFingerprint);
        return hash;
    }

    private static byte[] ReadOutputBytes(
        AssetArtifactInfo artifact,
        string path
    ) {
        byte[] bytes = IOFile.ReadAllBytes(path);
        if (bytes.LongLength != artifact.length || Convert.ToHexString(SHA256.HashData(bytes)) != artifact.contentHash)
        {
            throw new InvalidDataException($"Artifact '{artifact.key}/{artifact.outputName}' failed integrity validation.");
        }
        return bytes;
    }

    private static void Append(
        IncrementalHash hash,
        string value
    ) {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }

    private static AssetArtifactOutputData WriteOutput(
        string outputRoot,
        string outputName,
        ReadOnlyMemory<byte> bytes,
        int index,
        AssetDeploymentScope deploymentScope
    ) {
        string fileName = index.ToString("D4") + ".bin";
        string path = Path.Combine(outputRoot, fileName);
        IOFile.WriteAllBytes(path, bytes.Span);
        return new AssetArtifactOutputData
        {
            name = outputName,
            fileName = fileName,
            contentHash = Convert.ToHexString(SHA256.HashData(bytes.Span)),
            length = bytes.Length,
            deploymentScope = deploymentScope
        };
    }

    private static bool IsContentHash(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length != SHA256_HEX_LENGTH)
        {
            return false;
        }
        foreach (char digit in value)
        {
            if (digit is not (>= '0' and <= '9') and not (>= 'A' and <= 'F'))
            {
                return false;
            }
        }
        return true;
    }

    internal readonly record struct ArtifactDirectory(
        string key,
        string path,
        DateTime lastWriteUtc,
        long size
    );
}
