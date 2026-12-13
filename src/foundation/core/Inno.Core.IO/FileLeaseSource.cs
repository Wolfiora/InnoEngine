using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.IO;

/// <summary>
/// Acquires file ownership with bounded retries and coordinated owner and leaf lifetimes.
/// </summary>
public readonly struct FileLeaseSource
{
    /// <summary>
    /// Waits for exclusive ownership without blocking an owner thread or changing shared data.
    /// </summary>
    /// <param name="path">
    /// The absolute lease file path; all participants must use the same persistent path.
    /// </param>
    /// <param name="timeout">
    /// The maximum wait, or <see cref="Timeout.InfiniteTimeSpan"/> for no time limit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels waiting before ownership is returned.
    /// </param>
    /// <returns>
    /// The exclusive lease whose disposal permits the next participant to acquire ownership.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The path is empty or relative, or the timeout is negative and not infinite.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// Another participant retains ownership beyond the permitted wait.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Waiting was canceled; no lease is returned.
    /// </exception>
    /// <exception cref="IOException">
    /// The lease cannot be opened for a reason other than competing ownership.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The operating system denies access to the lease path.
    /// </exception>
    /// <remarks>
    /// Lease files remain after disposal. Removing them would let Unix processes lock different
    /// inodes for the same path while an earlier participant still owns the original inode.
    /// </remarks>
    public async ValueTask<FileLease> AcquireAsync(
        string path,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    ) => await AcquireCoreAsync(
        path,
        timeout,
        FileMode.OpenOrCreate,
        FileAccess.ReadWrite,
        FileShare.None,
        cancellationToken
    ).ConfigureAwait(false);

    /// <summary>
    /// Pins an existing generation against exclusive retirement while permitting other readers.
    /// </summary>
    /// <param name="path">
    /// The absolute persistent lease path previously initialized by an exclusive owner.
    /// </param>
    /// <param name="timeout">
    /// The maximum wait, or <see cref="Timeout.InfiniteTimeSpan"/> for no time limit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels waiting before ownership is returned.
    /// </param>
    /// <returns>
    /// A shared lease; an exclusive lease cannot be acquired until every reader releases ownership.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// The owner has not initialized the persistent lease file.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// An exclusive owner retains the file beyond the permitted wait.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Waiting was canceled; no lease is returned.
    /// </exception>
    public async ValueTask<FileLease> AcquireSharedAsync(
        string path,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    ) => await AcquireCoreAsync(
        path,
        timeout,
        FileMode.Open,
        FileAccess.Read,
        FileShare.Read,
        cancellationToken
    ).ConfigureAwait(false);

    /// <summary>
    /// Acquires owner reading rights before opening or waiting for a leaf lease.
    /// </summary>
    /// <param name="coordinationPath">
    /// The persistent owner gate, never removed by retirement.
    /// </param>
    /// <param name="leafPath">
    /// A distinct leaf path within the same owner boundary.
    /// </param>
    /// <param name="timeout">
    /// The complete wait budget, or infinite.
    /// </param>
    /// <param name="shared">
    /// Whether the leaf permits simultaneous readers.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation while waiting for either gate.
    /// </param>
    /// <returns>
    /// Ownership retaining both gates until disposal.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A path is relative, the leaf escapes its owner, or the budget is invalid.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// The complete wait budget expires.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The caller cancels before ownership is returned.
    /// </exception>
    public async ValueTask<CoordinatedFileLease> AcquireCoordinatedAsync(
        string coordinationPath,
        string leafPath,
        TimeSpan timeout,
        bool shared = false,
        CancellationToken cancellationToken = default
    ) {
        var paths = new PathBoundary();
        if (!Path.IsPathFullyQualified(coordinationPath) || !Path.IsPathFullyQualified(leafPath))
        {
            throw new ArgumentException("Coordinated leases require absolute owner and leaf paths.");
        }
        string ownerPath = Path.GetFullPath(coordinationPath);
        string leaf = Path.GetFullPath(leafPath);
        string root = Path.GetDirectoryName(ownerPath)!;
        paths.RequireUnlinkedPath(root, leaf);
        if (string.Equals(ownerPath, leaf, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new ArgumentException("The leaf must differ from its persistent owner gate.", nameof(leafPath));
        }
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        Stopwatch elapsed = Stopwatch.StartNew();
        if (!File.Exists(ownerPath))
        {
            using (await AcquireAsync(ownerPath, Remaining(), cancellationToken).ConfigureAwait(false)) { }
        }
        FileLease owner = await AcquireSharedAsync(ownerPath, Remaining(), cancellationToken).ConfigureAwait(false);
        try
        {
            if (shared && !File.Exists(leaf))
            {
                using (await AcquireAsync(leaf, Remaining(), cancellationToken).ConfigureAwait(false)) { }
            }
            FileLease acquired = shared
                                 ? await AcquireSharedAsync(leaf, Remaining(), cancellationToken).ConfigureAwait(false)
                                 : await AcquireAsync(leaf, Remaining(), cancellationToken).ConfigureAwait(false);
            return new(owner, acquired);
        }
        catch
        {
            owner.Dispose();
            throw;
        }

        TimeSpan Remaining()
            => timeout == Timeout.InfiniteTimeSpan
               ? timeout
               : timeout > elapsed.Elapsed ? timeout - elapsed.Elapsed : TimeSpan.Zero;
    }

    private async ValueTask<FileLease> AcquireCoreAsync(
        string path,
        TimeSpan timeout,
        FileMode mode,
        FileAccess access,
        FileShare sharing,
        CancellationToken cancellationToken
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("A file lease requires an absolute path.", nameof(path));
        }
        if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var stream = new FileStream(path, mode, access, sharing);
                if (cancellationToken.IsCancellationRequested)
                {
                    stream.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                return new FileLease(stream);
            }
            catch (IOException failure) when (IsCompetingOwnership(failure))
            {
                if (timeout != Timeout.InfiniteTimeSpan && elapsed.Elapsed >= timeout)
                {
                    throw new TimeoutException($"File ownership timed out at '{path}'.", failure);
                }
                TimeSpan delay = TimeSpan.FromMilliseconds(20);
                if (timeout != Timeout.InfiniteTimeSpan && timeout - elapsed.Elapsed < delay)
                {
                    delay = timeout - elapsed.Elapsed;
                }
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private bool IsCompetingOwnership(IOException failure)
        // .NET reports Unix flock contention as raw errno; Darwin uses EWOULDBLOCK 35.
        => OperatingSystem.IsWindows()
           ? (failure.HResult & 0xFFFF) is 32 or 33
           : failure.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);
}
