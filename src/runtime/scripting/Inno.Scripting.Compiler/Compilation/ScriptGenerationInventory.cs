using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using Inno.Core.IO;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptGenerationInventory
{
    private const string INVENTORY_FILE = "generation.cache";
    private const int ENTRY_LIMIT = 16_384;
    private const int ENTRY_SIZE = sizeof(long) + SHA256.HashSizeInBytes;
    private const long BYTE_LIMIT = 4L * 1024 * 1024 * 1024;

    internal IReadOnlyDictionary<string, string> Write(
        string directory,
        IReadOnlyList<string> files,
        CancellationToken cancellationToken
    ) {
        if (files.Count > ENTRY_LIMIT)
        {
            throw new InvalidDataException("The script generation contains too many artifacts.");
        }
        using var inventory = new FileStream(Path.Combine(directory, INVENTORY_FILE), FileMode.CreateNew, FileAccess.Write);
        var fingerprints = new Dictionary<string, string>(files.Count, StringComparer.Ordinal);
        Span<byte> entry = stackalloc byte[ENTRY_SIZE];
        long remaining = BYTE_LIMIT;
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using FileStream artifact = OpenArtifact(directory, file);
            remaining -= artifact.Length;
            if (remaining < 0)
            {
                throw new InvalidDataException("The script generation exceeds its artifact size limit.");
            }
            BinaryPrimitives.WriteInt64LittleEndian(entry, artifact.Length);
            _ = SHA256.HashData(artifact, entry[sizeof(long)..]);
            inventory.Write(entry);
            fingerprints.Add(file, Convert.ToHexString(entry[sizeof(long)..]));
        }
        return new ReadOnlyDictionary<string, string>(fingerprints);
    }

    internal IReadOnlyDictionary<string, string>? ReadVerified(
        string directory,
        IReadOnlyList<string> files,
        IReadOnlyDictionary<string, string>? expectedDependencies,
        CancellationToken cancellationToken
    ) {
        if (files.Count > ENTRY_LIMIT)
        {
            return null;
        }
        using FileStream inventory = OpenArtifact(directory, INVENTORY_FILE);
        if (inventory.Length != (long)files.Count * ENTRY_SIZE)
        {
            return null;
        }
        var fingerprints = new Dictionary<string, string>(files.Count, StringComparer.Ordinal);
        Span<byte> entry = stackalloc byte[ENTRY_SIZE];
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        long remaining = BYTE_LIMIT;
        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            inventory.ReadExactly(entry);
            using FileStream artifact = OpenArtifact(directory, file);
            remaining -= artifact.Length;
            if (remaining < 0 || artifact.Length != BinaryPrimitives.ReadInt64LittleEndian(entry))
            {
                return null;
            }
            _ = SHA256.HashData(artifact, digest);
            if (!digest.SequenceEqual(entry[sizeof(long)..]))
            {
                return null;
            }
            string fingerprint = Convert.ToHexString(digest);
            if (expectedDependencies is not null
                && expectedDependencies.TryGetValue(file, out string? expected)
                && fingerprint != expected
            ) {
                return null;
            }
            fingerprints.Add(file, fingerprint);
        }
        return new ReadOnlyDictionary<string, string>(fingerprints);
    }

    private static FileStream OpenArtifact(
        string directory,
        string name
    ) {
        var paths = new PathBoundary();
        return new(
            paths.RequireUnlinkedPath(directory, Path.Combine(directory, name)),
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read | FileShare.Delete
        );
    }
}
