using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Core.IO;

namespace Inno.Build.Toolchains.Bgfx.Tools;

/// <summary>
/// Retains successful shaderc and texturec artifacts on disk, addressed by every input of the tool invocation.
/// </summary>
/// <remarks>
/// Entries are immutable and self-verifying, so concurrent processes may share one directory without a lease. The
/// directory is bounded: publishing past the entry or byte budget removes the least recently used entries.
/// </remarks>
internal sealed class BgfxToolArtifactCache
{
    private const string SHADER_STAGE_SCHEMA = "inno-bgfx-shader-stage-1";
    private const string TEXTURE_SCHEMA = "inno-bgfx-texture-1";
    private const string EXTENSION = ".artifact";
    private const int HASH_BYTES = 32;
    private const int MAX_ENTRIES = 4096;
    private const long MAX_BYTES = 1024L * 1024 * 1024;
    private const int MAX_ENTRY_BYTES = 128 * 1024 * 1024;

    private readonly string m_directory;
    private readonly object m_identityGate = new();
    private readonly Dictionary<string, (long length, DateTime written, string hash)> m_fileIdentities = new(StringComparer.Ordinal);

    /// <summary>
    /// Addresses the cache stored in one absolute directory. The directory is created by the first publication.
    /// </summary>
    /// <param name="directory">
    /// The absolute directory that owns the entries.
    /// </param>
    public BgfxToolArtifactCache(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Path.IsPathFullyQualified(directory))
        {
            throw new ArgumentException("A tool artifact cache requires an absolute directory.", nameof(directory));
        }
        m_directory = Path.GetFullPath(directory);
    }

    /// <summary>
    /// Derives a shader stage key from the compiler executable, its includes, the generated sources and the semantic arguments.
    /// </summary>
    /// <param name="executablePath">
    /// The shaderc executable whose content identifies the compiler.
    /// </param>
    /// <param name="includePaths">
    /// The include files staged beside the generated source.
    /// </param>
    /// <param name="source">
    /// The generated stage source.
    /// </param>
    /// <param name="varying">
    /// The generated varying definition, or null when the stage has none.
    /// </param>
    /// <param name="semanticArguments">
    /// The compiler arguments that select the stage, profile and definitions.
    /// </param>
    /// <returns>
    /// The lowercase hexadecimal key of the invocation.
    /// </returns>
    public string CreateShaderStageKey(
        string executablePath,
        IEnumerable<string> includePaths,
        string source,
        string? varying,
        IEnumerable<string> semanticArguments
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, SHADER_STAGE_SCHEMA);
        Append(hash, IdentifyFile(executablePath));
        foreach (string include in includePaths)
        {
            Append(hash, Path.GetFileName(include));
            Append(hash, IdentifyFile(include));
        }
        Append(hash, source);
        Append(hash, varying is null ? "0" : "1");
        Append(hash, varying ?? string.Empty);
        foreach (string argument in semanticArguments)
        {
            Append(hash, argument);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Derives a texture key from the compiler executable, the encoded source image and the semantic arguments.
    /// </summary>
    /// <param name="executablePath">
    /// The texturec executable whose content identifies the compiler.
    /// </param>
    /// <param name="source">
    /// The complete encoded source image.
    /// </param>
    /// <param name="semanticArguments">
    /// The compiler arguments that select the format, mip chain and color space.
    /// </param>
    /// <returns>
    /// The lowercase hexadecimal key of the invocation.
    /// </returns>
    public string CreateTextureKey(
        string executablePath,
        ReadOnlySpan<byte> source,
        IEnumerable<string> semanticArguments
    ) {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Append(hash, TEXTURE_SCHEMA);
        Append(hash, IdentifyFile(executablePath));
        Append(hash, Convert.ToHexStringLower(SHA256.HashData(source)));
        foreach (string argument in semanticArguments)
        {
            Append(hash, argument);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Reads a verified entry and marks it as recently used. A missing or damaged entry reports a miss.
    /// </summary>
    /// <param name="key">
    /// The key returned by <see cref="CreateShaderStageKey"/> or <see cref="CreateTextureKey"/>.
    /// </param>
    /// <param name="bytes">
    /// The artifact on a hit; otherwise empty.
    /// </param>
    /// <returns>
    /// True when a verified entry was read.
    /// </returns>
    public bool TryRead(
        string key,
        out byte[] bytes
    ) {
        bytes = [];
        string path = GetPath(key);
        try
        {
            byte[] entry = File.ReadAllBytes(path);
            if (entry.Length <= HASH_BYTES
                || !SHA256.HashData(entry.AsSpan(HASH_BYTES)).AsSpan().SequenceEqual(entry.AsSpan(0, HASH_BYTES))
            ) {
                File.Delete(path);
                return false;
            }
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            bytes = entry[HASH_BYTES..];
            return true;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Publishes a successful artifact atomically, then enforces the directory budget.
    /// </summary>
    /// <param name="key">
    /// The key returned by <see cref="CreateShaderStageKey"/> or <see cref="CreateTextureKey"/>.
    /// </param>
    /// <param name="bytes">
    /// The artifact produced by the tool.
    /// </param>
    public void Write(
        string key,
        ReadOnlySpan<byte> bytes
    ) {
        if (bytes.IsEmpty || bytes.Length > MAX_ENTRY_BYTES)
        {
            return;
        }
        var entry = new byte[HASH_BYTES + bytes.Length];
        SHA256.HashData(bytes, entry);
        bytes.CopyTo(entry.AsSpan(HASH_BYTES));
        try
        {
            Directory.CreateDirectory(m_directory);
            new AtomicFile().WriteAllBytes(GetPath(key), entry);
            Trim();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            // The cache is an optimization; the compiled result is still returned to the caller.
        }
    }

    private void Trim()
    {
        FileInfo[] entries = new DirectoryInfo(m_directory).GetFiles("*" + EXTENSION);
        long total = entries.Sum(static entry => entry.Length);
        if (entries.Length <= MAX_ENTRIES && total <= MAX_BYTES)
        {
            return;
        }
        int count = entries.Length;
        foreach (FileInfo entry in entries.OrderBy(static entry => entry.LastWriteTimeUtc))
        {
            if (count <= MAX_ENTRIES / 2 && total <= MAX_BYTES / 2)
            {
                break;
            }
            long length = entry.Length;
            entry.Delete();
            count--;
            total -= length;
        }
    }

    private string GetPath(string key) => Path.Combine(m_directory, key + EXTENSION);

    private string IdentifyFile(string path)
    {
        var file = new FileInfo(path);
        (long length, DateTime written) current = (file.Length, file.LastWriteTimeUtc);
        lock (m_identityGate)
        {
            if (m_fileIdentities.TryGetValue(path, out (long length, DateTime written, string hash) known)
                && known.length == current.length
                && known.written == current.written
            ) {
                return known.hash;
            }
        }
        using FileStream stream = File.OpenRead(path);
        string hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        lock (m_identityGate)
        {
            m_fileIdentities[path] = (current.length, current.written, hash);
        }
        return hash;
    }

    private static void Append(
        IncrementalHash hash,
        string value
    ) {
        Span<byte> length = stackalloc byte[sizeof(int)];
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
        hash.AppendData(length);
        hash.AppendData(bytes);
    }
}
