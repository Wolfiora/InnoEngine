using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.IO;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptArtifactCache
{
    private const int BUILD_KEY_LENGTH = 64;
    private const int MAXIMUM_ENTRIES = 1_024;
    private const long DEFAULT_MAXIMUM_SIZE = 4L * 1024 * 1024 * 1024;
    private readonly FileLeaseSource m_leases = new();
    private readonly TimeSpan m_gracePeriod = TimeSpan.FromDays(7);

    private readonly string m_root;

    internal ScriptArtifactCache(string root)
    {
        m_root = Path.GetFullPath(root);
        Directory.CreateDirectory(m_root);
    }

    internal FileLease AcquireExclusive(string directory)
        => m_leases.AcquireAsync(LeasePath(directory), TimeSpan.Zero).AsTask().GetAwaiter().GetResult();

    internal FileLease AcquireReader(string directory)
    {
        string path = LeasePath(directory);
        if (!File.Exists(path))
        {
            using FileLease creation = m_leases.AcquireAsync(path, TimeSpan.FromSeconds(5)).AsTask().GetAwaiter().GetResult();
        }
        FileLease reader = m_leases.AcquireSharedAsync(path, TimeSpan.FromSeconds(5)).AsTask().GetAwaiter().GetResult();
        if (!Directory.Exists(directory))
        {
            reader.Dispose();
            throw new DirectoryNotFoundException(directory);
        }
        return reader;
    }

    internal int Collect(IEnumerable<string?> protectedDirectories)
    {
        HashSet<string> protectedPaths = protectedDirectories
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(static value => Path.GetFullPath(value!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        DateTime cutoff = DateTime.UtcNow - m_gracePeriod;
        string assemblyRoot = Path.Combine(m_root, ".assemblies");
        IEnumerable<string> candidates = Directory.EnumerateDirectories(m_root);
        if (Directory.Exists(assemblyRoot))
        {
            candidates = candidates.Concat(Directory.EnumerateDirectories(assemblyRoot));
        }
        List<Entry> discoveredEntries = [];
        foreach (string path in candidates.Where(IsArtifactDirectory))
        {
            if (TryCreateEntry(path, out Entry entry))
            {
                discoveredEntries.Add(entry);
            }
        }
        Entry[] entries = discoveredEntries
            .OrderBy(static entry => entry.lastWriteUtc)
            .ToArray();
        long totalSize = entries.Sum(static entry => entry.size);
        int removed = 0;
        foreach (Entry entry in entries)
        {
            if (protectedPaths.Contains(entry.path))
            {
                continue;
            }
            if (entry.lastWriteUtc > cutoff && totalSize <= DEFAULT_MAXIMUM_SIZE && entries.Length - removed <= MAXIMUM_ENTRIES)
            {
                continue;
            }
            try
            {
                using FileLease eviction = AcquireExclusive(entry.path);
                Directory.Delete(entry.path, recursive: true);
                totalSize -= entry.size;
                removed++;
            }
            catch (TimeoutException)
            {
                // This bucket includes a leased generation.
            }
            catch (IOException)
            {
                // A concurrent metadata reader can temporarily retain a platform handle.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only cache entries are retried during a later editor idle cycle.
            }
        }
        removed += CollectStaleStaging(Path.Combine(m_root, ".staging"), cutoff);
        removed += CollectStaleStaging(Path.Combine(m_root, ".assembly-staging"), cutoff);
        return removed;
    }

    private string LeasePath(string directory)
    {
        string key = Path.GetFileName(directory);
        return Path.Combine(m_root, ".leases", key[..3] + ".lock");
    }

    private int CollectStaleStaging(
        string root,
        DateTime cutoff
    ) {
        if (!Directory.Exists(root))
        {
            return 0;
        }

        int removed = 0;
        foreach (string path in Directory.EnumerateDirectories(root))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(path) > cutoff)
                {
                    continue;
                }
                Directory.Delete(path, recursive: true);
                removed++;
            }
            catch (IOException)
            {
                // A live or recently interrupted compiler can temporarily retain a platform handle.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only staging directories are retried during a later editor idle cycle.
            }
        }
        return removed;
    }

    private bool IsArtifactDirectory(string path)
    {
        string name = Path.GetFileName(path);
        return name.Length == BUILD_KEY_LENGTH
               && name.All(static character => char.IsAsciiHexDigit(character));
    }

    private bool TryCreateEntry(
        string path,
        out Entry entry
    ) {
        try
        {
            long size = new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(static file => file.Length);
            entry = new Entry(Path.GetFullPath(path), Directory.GetLastWriteTimeUtc(path), size);
            return true;
        }
        catch (IOException)
        {
            entry = default;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            entry = default;
            return false;
        }
    }

    private readonly record struct Entry(
        string path,
        DateTime lastWriteUtc,
        long size
    );
}
