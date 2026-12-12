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

internal sealed class ScriptPackageSnapshotStore(string directory)
{
    private const int ENTRY_LIMIT = 16;
    private const int ENTRY_BYTE_LIMIT = 1_048_576;
    private const string EXTENSION = ".snapshot.json";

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
                    ScriptPackageSnapshot? previous = Read(selection);
                    ScriptPackageAssets? assets = refresh ? null : previous?.TryReadAssets(cancellationToken);
                    if (assets is null)
                    {
                        ScriptPackageSnapshot snapshot;
                        (assets, snapshot) = await resolve(cancellationToken).ConfigureAwait(false);
                        if (previous is not null)
                        {
                            snapshot.VerifyRetainedAssets(previous);
                        }
                        await PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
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

    private ScriptPackageSnapshot? Read(string selection)
    {
        try
        {
            using var stream = new FileStream(
                PathBoundary.RequireUnlinkedPath(directory, SnapshotPath(selection)),
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read | FileShare.Delete
            );
            return stream.Length is > 0 and <= ENTRY_BYTE_LIMIT ? ScriptPackageSnapshot.Deserialize(selection, stream) : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task PublishAsync(
        ScriptPackageSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] payload = snapshot.Serialize();
        if (payload.Length > ENTRY_BYTE_LIMIT)
        {
            return;
        }
        Directory.CreateDirectory(directory);
        string path = PathBoundary.RequireUnlinkedPath(directory, SnapshotPath(snapshot.selection));
        string gate = PathBoundary.RequireUnlinkedPath(directory, Path.Combine(directory, "publication.lock"));
        using FileLease ownership = await FileLease.AcquireAsync(gate, Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        ScriptPackageSnapshot? previous = Read(snapshot.selection);
        if (previous is not null)
        {
            snapshot.VerifyRetainedAssets(previous);
        }
        FileInfo[] entries = new DirectoryInfo(directory).GetFiles();
        foreach (FileInfo staged in entries.Where(IsStagedEntry))
        {
            staged.Delete();
        }
        AtomicFile.WriteAllBytes(path, payload, overwrite: true, cancellationToken);
        foreach (FileInfo entry in entries
            .Where(file => file.FullName != path && IsOwnedEntry(file))
            .OrderByDescending(static file => file.LastWriteTimeUtc)
            .Skip(ENTRY_LIMIT - 1)
        ) {
            entry.Delete();
        }
    }

    private string SnapshotPath(string selection) => Path.Combine(directory, selection + EXTENSION);

    private static bool IsOwnedEntry(FileInfo file)
        => file.Name.Length == 64 + EXTENSION.Length
           && IsSnapshotName(file.Name)
           && (file.Attributes & FileAttributes.ReparsePoint) == 0;

    private static bool IsStagedEntry(FileInfo file)
        => file.Name.Length > 64 + EXTENSION.Length
           && IsSnapshotName(file.Name)
           && AtomicFile.IsCandidatePath(file.Name)
           && (file.Attributes & FileAttributes.ReparsePoint) == 0;

    private static bool IsSnapshotName(string name)
        => name.AsSpan(64, EXTENSION.Length).SequenceEqual(EXTENSION)
           && name.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdef") < 0;
}
