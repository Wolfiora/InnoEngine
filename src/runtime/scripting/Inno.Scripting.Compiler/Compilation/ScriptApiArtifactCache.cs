using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Core.IO;

namespace Inno.Scripting.Compiler;

internal sealed class ScriptApiArtifactCache
{
    private const long MAXIMUM_SIZE = 512L * 1024 * 1024;
    private readonly FileLeaseSource m_leases = new();
    private readonly TimeSpan m_gracePeriod = TimeSpan.FromDays(7);

    internal int Collect(
        string root,
        IEnumerable<string?> protectedDirectories
    ) {
        if (!Directory.Exists(root))
        {
            return 0;
        }
        HashSet<string> protectedPaths = protectedDirectories
            .Where(static path => !string.IsNullOrWhiteSpace(path))
            .Select(static path => Path.GetFullPath(path!))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Entry[] entries = Directory.EnumerateDirectories(root)
            .SelectMany(static profile => Directory.EnumerateDirectories(profile))
            .Select(TryCreateEntry)
            .OfType<Entry>()
            .OrderBy(static entry => entry.lastWriteUtc)
            .ThenBy(static entry => entry.path, StringComparer.Ordinal)
            .ToArray();
        long totalSize = entries.Sum(static entry => entry.size);
        DateTime cutoff = DateTime.UtcNow - m_gracePeriod;
        int removed = 0;
        foreach (Entry entry in entries)
        {
            if (protectedPaths.Contains(entry.path)
                || entry.lastWriteUtc > cutoff && totalSize <= MAXIMUM_SIZE && entries.Length - removed <= 512
            ) {
                continue;
            }
            try
            {
                using FileLease writer = m_leases.AcquireAsync(entry.path + ".lock", TimeSpan.Zero)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                using FileLease readers = m_leases.AcquireAsync(entry.path + ".readers", TimeSpan.Zero)
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
                Directory.Delete(entry.path, recursive: true);
                totalSize -= entry.size;
                removed++;
            }
            catch (TimeoutException)
            {
                // A builder or a compiler still owns this fingerprint.
            }
            catch (IOException)
            {
                // A compiler process can temporarily retain a reference artifact.
            }
            catch (UnauthorizedAccessException)
            {
                // Read-only entries are retried during a later collection pass.
            }
        }
        return removed;
    }

    private Entry? TryCreateEntry(string path)
    {
        try
        {
            long size = new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(static file => file.Length);
            return new Entry(Path.GetFullPath(path), Directory.GetLastWriteTimeUtc(path), size);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private sealed record Entry(
        string path,
        DateTime lastWriteUtc,
        long size
    );
}
