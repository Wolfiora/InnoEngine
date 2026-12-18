using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Core.Jobs;

namespace Inno.Build.Toolchains;

internal sealed class NativeInputReadCache
{
    private readonly JobResourceClient m_jobs = new();
    private readonly NativeBuildInputState m_state;
    private readonly string m_phase;
    private readonly Dictionary<(string path, string exclusions), IReadOnlyList<(string relative, string physical)>> m_roots;
    private readonly Dictionary<string, byte[]> m_hashes;
    private readonly PhysicalPathResolver m_physicalPaths;
    private readonly Dictionary<string, string> m_readingPaths;

    internal NativeInputReadCache(
        NativeBuildInputState state,
        string phase = "initial"
    ) {
        m_state = state;
        m_phase = phase;
        m_roots = [];
        m_hashes = new(pathComparer);
        m_physicalPaths = new(pathComparer);
        m_readingPaths = new(pathComparer);
    }

    internal StringComparer pathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal byte[] GetFrozenHash(string path)
        => m_hashes.TryGetValue(m_physicalPaths.Resolve(path), out byte[]? hash)
           ? hash
           : throw new InvalidOperationException($"Native input '{path}' was not frozen by this operation's recipe.");

    internal NativeInputSnapshot CaptureRecordedInputs(string engineRoot)
        => new(
            m_readingPaths.Where(entry => m_hashes.ContainsKey(entry.Value)).Select(entry => new NativeInputSnapshot.Entry(
                NativeBuildInput.FromPath(engineRoot, entry.Key).logicalPath,
                entry.Key,
                m_hashes[entry.Value]
            ))
        );

    internal string[][] CaptureRootMembership()
        => m_roots.OrderBy(static pair => pair.Key.path, pathComparer)
            .ThenBy(static pair => pair.Key.exclusions, StringComparer.Ordinal)
            .Select(
                pair => new[] { pair.Key.path, pair.Key.exclusions }
                    .Concat(pair.Value.Select(static entry => entry.relative).Order(StringComparer.Ordinal))
                    .ToArray()
            )
            .ToArray();

    internal IReadOnlyList<(string relative, string physical)> Enumerate(
        NativeBuildInput input,
        CancellationToken cancellationToken
    ) {
        string path = input.physicalPath;
        (string path, string exclusions) key = (path, string.Join('\0', input.excludedDirectories));
        if (m_roots.TryGetValue(key, out IReadOnlyList<(string relative, string physical)>? cached))
        {
            return cached;
        }
        List<(string relative, string physical)> files = [];
        if (File.Exists(path))
        {
            files.Add((string.Empty, path));
        }
        else if (Directory.Exists(path))
        {
            EnumerateDirectory(
                path,
                string.Empty,
                files,
                new HashSet<string>(pathComparer),
                new HashSet<string>(input.excludedDirectories, StringComparer.Ordinal),
                cancellationToken
            );
        }
        else
        {
            throw new FileNotFoundException("A declared native build input is unavailable.", path);
        }
        cached = files.AsReadOnly();
        m_roots.Add(key, cached);
        return cached;
    }

    internal byte[][] Hash(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken
    ) {
        var physicalPaths = new string[paths.Count];
        List<string> pending = [];
        var unique = new HashSet<string>(pathComparer);
        for (int index = 0; index < paths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string readingPath = Path.GetFullPath(paths[index]);
            string physical = ResolveReadingPath(readingPath);
            physicalPaths[index] = physical;
            if (m_hashes.ContainsKey(physical) || !unique.Add(physical))
            {
                m_state.RecordReuse(m_phase);
            }
            else
            {
                pending.Add(physical);
            }
        }
        var hashes = new byte[pending.Count][];
        var bytes = new long[pending.Count];
        var opened = new bool[pending.Count];
        ExceptionDispatchInfo? failure = null;
        try
        {
            if (pending.Count == 1)
            {
                Read(0);
            }
            else if (pending.Count > 1)
            {
                m_jobs.ForEach(
                    Enumerable.Range(0, pending.Count),
                    new ParallelOptions
                    {
                        MaxDegreeOfParallelism = Environment.ProcessorCount,
                        CancellationToken = cancellationToken
                    },
                    (
                        index,
                        loop
                    ) =>
                    {
                        try
                        {
                            Read(index);
                        }
                        catch (Exception exception)
                        {
                            Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(exception), null);
                            loop.Stop();
                        }
                    }
                );
            }
            failure?.Throw();
            cancellationToken.ThrowIfCancellationRequested();
        }
        finally
        {
            // Initial capture holds the state gate. Workers only read bytes; record after all workers drain.
            for (int index = 0; index < pending.Count; index++)
            {
                if (opened[index])
                {
                    m_state.RecordHash(bytes[index], m_phase);
                }
            }
        }
        // Publish this batch only after every read succeeds; failed/canceled batches never become frozen inputs.
        for (int index = 0; index < pending.Count; index++)
        {
            m_hashes.Add(pending[index], hashes[index]);
        }
        return physicalPaths.Select(path => m_hashes[path]).ToArray();

        void Read(int index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var input = new FileStream(pending[index], FileMode.Open, FileAccess.Read, FileShare.Read, 1);
            opened[index] = true;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                int first = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                bytes[index] = first;
                if (first < buffer.Length)
                {
                    hashes[index] = SHA256.HashData(buffer.AsSpan(0, first));
                    return;
                }
                using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                digest.AppendData(buffer);
                int length;
                while ((length = input.Read(buffer)) != 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    digest.AppendData(buffer.AsSpan(0, length));
                    bytes[index] += length;
                }
                hashes[index] = digest.GetHashAndReset();
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }

    private string ResolveReadingPath(string path)
    {
        if (!m_readingPaths.TryGetValue(path, out string? physical))
        {
            physical = m_physicalPaths.Resolve(path);
            m_readingPaths.Add(path, physical);
        }
        return physical;
    }

    private void EnumerateDirectory(
        string directory,
        string relativeRoot,
        List<(string relative, string physical)> files,
        HashSet<string> ancestors,
        HashSet<string> exclusions,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        string physicalRoot = m_physicalPaths.Resolve(directory);
        if (!ancestors.Add(physicalRoot))
        {
            throw new IOException($"A native input contains a directory link cycle at '{directory}'.");
        }
        try
        {
            foreach (FileSystemInfo entry in new DirectoryInfo(physicalRoot).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = entry.Name;
                if (name == ".git")
                {
                    continue;
                }
                string path = Path.Combine(directory, name);
                if (entry is DirectoryInfo)
                {
                    if (name is not (".build" or "bin" or "obj" or "__pycache__") && !exclusions.Contains(relativeRoot + name))
                    {
                        EnumerateDirectory(path, relativeRoot + name + "/", files, ancestors, exclusions, cancellationToken);
                    }
                    continue;
                }
                // The enumeration already resolved the parent and captured each ordinary file's attributes.
                // Reparse points still go through the phase's physical path resolver.
                if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    m_readingPaths.TryAdd(path, entry.FullName);
                }
                files.Add((relativeRoot + name, path));
            }
        }
        finally
        {
            ancestors.Remove(physicalRoot);
        }
    }
}
