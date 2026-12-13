using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Content;
using Inno.Core.IO;
using Inno.Core.Serialization;

namespace Inno.Build;

/// <summary>
/// Writes the deterministic runtime content format shared by the Editor and Player.
/// </summary>
public sealed class ContentPackWriter
{
    private const int COPY_BUFFER_SIZE = 128 * 1024;
    private readonly DateTimeOffset m_archiveTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly ContentReadLimits m_limits = new();

    /// <summary>
    /// Creates a content-addressed pack from an owned, immutable deployment tree.
    /// </summary>
    /// <param name="sourceRoot">
    /// The input tree containing the files to package.
    /// </param>
    /// <param name="contentRoot">
    /// The separate directory for the staged and published pack.
    /// </param>
    /// <param name="serialization">
    /// The borrowed converter generation used to encode the content index.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels packing before the pack is published.
    /// </param>
    /// <returns>
    /// The published path and the SHA-256 identity of the complete pack.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A payload or the complete pack exceeds the default runtime reading limits.
    /// </exception>
    public async ValueTask<(string packPath, string contentHash)> WriteAsync(
        string sourceRoot,
        string contentRoot,
        SerializationGeneration serialization,
        CancellationToken cancellationToken
    ) {
        var contentPackIndexCodec = new ContentPackIndexCodec();
        var paths = new PathBoundary();
        var atomicFile = new AtomicFile();
        Directory.CreateDirectory(contentRoot);
        string temporary = Path.Combine(contentRoot, ".content.pack.staging-" + Guid.NewGuid().ToString("N"));
        string[] files = paths.EnumerateFiles(sourceRoot)
            .Take(m_limits.entryCount + 1)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();
        if (files.Length > m_limits.entryCount)
        {
            throw new InvalidDataException("The deployment tree contains too many content entries.");
        }
        ContentKey[] keys = files.Select(file => new ContentKey(Path.GetRelativePath(sourceRoot, file).Replace('\\', '/'))).ToArray();
        _ = new ContentPackIndex(keys.Select(static key => new ContentEntry(key, 0, new string('0', 64))));
        byte[] buffer = ArrayPool<byte>.Shared.Rent(COPY_BUFFER_SIZE);
        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                COPY_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            ))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                List<ContentEntry> entries = [];
                long totalLength = 0;
                using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                for (int index = 0; index < files.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ZipArchiveEntry entry = archive.CreateEntry(keys[index].value!, CompressionLevel.Optimal);
                    entry.LastWriteTime = m_archiveTime;
                    await using Stream output = entry.Open();
                    await using var input = new FileStream(
                        files[index],
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        COPY_BUFFER_SIZE,
                        FileOptions.Asynchronous | FileOptions.SequentialScan
                    );
                    if (input.Length > m_limits.entryBytes || input.Length > m_limits.totalBytes - totalLength)
                    {
                        throw new InvalidDataException($"Content entry '{keys[index]}' exceeds the pack writing budget.");
                    }
                    long length = 0;
                    int read;
                    Memory<byte> inputBuffer = buffer.AsMemory(0, COPY_BUFFER_SIZE);
                    while ((read = await input.ReadAsync(inputBuffer, cancellationToken).ConfigureAwait(false)) != 0)
                    {
                        length += read;
                        totalLength += read;
                        if (length > m_limits.entryBytes || totalLength > m_limits.totalBytes || stream.Position > m_limits.packBytes)
                        {
                            throw new InvalidDataException($"Content entry '{keys[index]}' exceeds the pack writing budget.");
                        }
                        hash.AppendData(buffer.AsSpan(0, read));
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    }
                    entries.Add(new ContentEntry(keys[index], length, Convert.ToHexString(hash.GetHashAndReset())));
                }
                var inventory = new ContentPackIndex(entries);
                byte[] indexBytes = contentPackIndexCodec.Encode(inventory, serialization);
                if (indexBytes.Length > m_limits.indexBytes)
                {
                    throw new InvalidDataException("The content inventory exceeds the pack writing budget.");
                }
                ZipArchiveEntry indexEntry = archive.CreateEntry(ContentPackIndex.INDEX_KEY, CompressionLevel.Optimal);
                indexEntry.LastWriteTime = m_archiveTime;
                await using Stream indexOutput = indexEntry.Open();
                await indexOutput.WriteAsync(indexBytes, cancellationToken).ConfigureAwait(false);
            }
            cancellationToken.ThrowIfCancellationRequested();
            string contentHash;
            await using (var input = new FileStream(
                temporary,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                COPY_BUFFER_SIZE,
                FileOptions.Asynchronous | FileOptions.SequentialScan
            )) {
                if (input.Length > m_limits.packBytes)
                {
                    throw new InvalidDataException("The encoded content pack exceeds its writing budget.");
                }
                contentHash = Convert.ToHexString(await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false));
            }
            cancellationToken.ThrowIfCancellationRequested();
            string packPath = Path.Combine(contentRoot, $"content-{contentHash}.pack");
            atomicFile.Install(temporary, packPath);
            return (packPath, contentHash);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
