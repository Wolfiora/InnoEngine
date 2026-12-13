using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Inno.Core.IO;

internal readonly struct FileSystemRename
{
    private const int RETRY_WINDOW_MILLISECONDS = 2000;
    private const int RETRY_INTERVAL_MILLISECONDS = 25;

    internal void MoveDirectory(
        string source,
        string destination,
        CancellationToken cancellationToken = default
    ) => Execute(() => Directory.Move(source, destination), cancellationToken);

    internal void MoveFile(
        string source,
        string destination,
        bool overwrite
    ) {
        var posix = new PosixFilePublication();
        if (overwrite || OperatingSystem.IsWindows())
        {
            Execute(() => File.Move(source, destination, overwrite), default);
            return;
        }
        // The SDK's Unix Move(false) can check absence and then replace a competing creator.
        // POSIX link creates the complete destination in one no-clobber filesystem operation.
        posix.Install(source, destination);
    }

    private static void Execute(
        Action rename,
        CancellationToken cancellationToken
    ) {
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                rename();
                return;
            }
            catch (Exception exception) when (IsTemporarilyBlocked(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= RETRY_WINDOW_MILLISECONDS)
                {
                    throw;
                }

                // Windows readers and indexers may briefly open files without delete sharing.
                // Retry only the atomic rename; permanent access failures retain their original exception.
                if (cancellationToken.CanBeCanceled)
                {
                    if (cancellationToken.WaitHandle.WaitOne(RETRY_INTERVAL_MILLISECONDS))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                }
                else
                {
                    Thread.Sleep(RETRY_INTERVAL_MILLISECONDS);
                }
            }
        }
    }

    private static bool IsTemporarilyBlocked(Exception exception)
        => OperatingSystem.IsWindows()
           && exception is IOException or UnauthorizedAccessException
           && exception.HResult is unchecked((int)0x8007_0005)
              or unchecked((int)0x8007_0020) or unchecked((int)0x8007_0021);
}
