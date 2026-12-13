using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.IO;
using Inno.Scripting.Compiler;

namespace Inno.Build;

/// <summary>
/// Shares immutable package images after materialization. A shared publication lease pins the archive
/// until its contents are copied. Only an exclusive publisher may replace or evict snapshots.
/// </summary>
internal sealed class ScriptPackageSnapshotStore(string directory)
{
    private const int ENTRY_LIMIT = 16;
    private const int CACHE_BYTE_LIMIT = 512 * 1024 * 1024;
    private const string EXTENSION = ".snapshot";
    private readonly ScriptPackageSnapshot.Reader m_scriptPackageSnapshotReader = new();
    private readonly PathBoundary m_paths = new();
    private readonly FileLeaseSource m_leases = new();
    private readonly AtomicFile m_atomicFile = new();

    private readonly ConcurrentDictionary<(string selection, bool refresh), TaskCompletionSource<ScriptPackageAssets>> m_requests = new();

    internal async ValueTask<ScriptPackageAssets> ResolveAsync(
        string selection,
        bool refresh,
        Func<CancellationToken, Task<(ScriptPackageAssets assets, ScriptPackageSnapshot snapshot)>> resolve,
        CancellationToken cancellationToken
    ) {
        (string selection, bool refresh) key = (selection, refresh);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var proposed = new TaskCompletionSource<ScriptPackageAssets>(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource<ScriptPackageAssets> flight = m_requests.GetOrAdd(key, proposed);
            bool ownsResolution = ReferenceEquals(proposed, flight);
            if (ownsResolution)
            {
                _ = RunAsync();
            }
            try
            {
                Task<ScriptPackageAssets> result = ownsResolution ? flight.Task : flight.Task.WaitAsync(cancellationToken);
                return await result.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ownsResolution && !cancellationToken.IsCancellationRequested)
            {
                // The original producer canceled. An independent caller can assume ownership.
            }

            async Task RunAsync()
            {
                try
                {
                    ScriptPackageSnapshot? previous = null;
                    ScriptPackageAssets? assets = null;
                    if (File.Exists(SnapshotPath(selection)))
                    {
                        string gate = PublicationPath();
                        using FileLease reader = File.Exists(gate)
                            ? await m_leases.AcquireSharedAsync(gate, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false)
                            : await m_leases.AcquireAsync(gate, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                        previous = Read(selection, refresh, out assets, cancellationToken);
                    }
                    if (assets is null)
                    {
                        ScriptPackageSnapshot snapshot;
                        (assets, snapshot) = await resolve(cancellationToken).ConfigureAwait(false);
                        if (previous is not null)
                        {
                            snapshot.VerifyRetainedAssets(previous);
                        }
                        await PublishAsync(snapshot, assets, cancellationToken).ConfigureAwait(false);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    RemoveFlight();
                    proposed.SetResult(assets);
                }
                catch (OperationCanceledException exception)
                {
                    RemoveFlight();
                    proposed.SetCanceled(exception.CancellationToken);
                }
                catch (Exception exception)
                {
                    RemoveFlight();
                    proposed.SetException(exception);
                }
            }

            void RemoveFlight()
                => m_requests.TryRemove(new KeyValuePair<(string, bool), TaskCompletionSource<ScriptPackageAssets>>(key, proposed));
        }
    }

    private ScriptPackageSnapshot? Read(
        string selection,
        bool refresh,
        out ScriptPackageAssets? assets,
        CancellationToken cancellationToken
    ) {
        assets = null;
        ScriptPackageSnapshot? snapshot = null;
        try
        {
            using var stream = new FileStream(
                m_paths.RequireUnlinkedPath(directory, SnapshotPath(selection)),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read
            );
            if (stream.Length is > 0 and <= ScriptPackageSnapshot.MAXIMUM_BYTES)
            {
                snapshot = m_scriptPackageSnapshotReader.Deserialize(selection, stream);
                if (!refresh)
                {
                    assets = snapshot?.ReadAssets(stream, cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            // A readable manifest can still verify retained SDK assets during a fresh resolution.
        }
        return snapshot;
    }

    private async Task PublishAsync(
        ScriptPackageSnapshot snapshot,
        ScriptPackageAssets assets,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] payload = snapshot.Serialize(assets);
        Directory.CreateDirectory(directory);
        string path = m_paths.RequireUnlinkedPath(directory, SnapshotPath(snapshot.selection));
        string gate = PublicationPath();
        using FileLease ownership = await m_leases.AcquireAsync(gate, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        ScriptPackageSnapshot? previous = Read(snapshot.selection, refresh: true, out _, cancellationToken);
        if (previous is not null)
        {
            snapshot.VerifyRetainedAssets(previous);
        }
        FileInfo[] entries = new DirectoryInfo(directory).GetFiles();
        foreach (FileInfo staged in entries.Where(IsStagedEntry))
        {
            staged.Delete();
        }
        long retainedBytes = payload.Length;
        int retainedEntries = 1;
        foreach (FileInfo entry in entries
            .Where(file => file.FullName != path && IsOwnedEntry(file))
            .OrderByDescending(static file => file.LastWriteTimeUtc)
            .ThenBy(static file => file.Name, StringComparer.Ordinal)
        ) {
            cancellationToken.ThrowIfCancellationRequested();
            if (retainedEntries >= ENTRY_LIMIT || entry.Length > CACHE_BYTE_LIMIT - retainedBytes)
            {
                entry.Delete();
                continue;
            }
            retainedEntries++;
            retainedBytes += entry.Length;
        }
        m_atomicFile.WriteAllBytes(path, payload, overwrite: true, cancellationToken);
    }

    private string SnapshotPath(string selection) => Path.Combine(directory, selection + EXTENSION);

    private string PublicationPath()
        => m_paths.RequireUnlinkedPath(directory, Path.Combine(directory, "publication.lock"));

    private bool IsOwnedEntry(FileInfo file)
        => file.Name.Length == 64 + EXTENSION.Length
           && IsSnapshotName(file.Name)
           && (file.Attributes & FileAttributes.ReparsePoint) == 0;

    private bool IsStagedEntry(FileInfo file)
{
        var atomicFile = new AtomicFile();
        return file.Name.Length > 64 + EXTENSION.Length
               && IsSnapshotName(file.Name)
               && atomicFile.IsCandidatePath(file.Name)
               && (file.Attributes & FileAttributes.ReparsePoint) == 0;
    }

    private bool IsSnapshotName(string name)
        => name.AsSpan(64, EXTENSION.Length).SequenceEqual(EXTENSION)
           && name.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdef") < 0;
}
