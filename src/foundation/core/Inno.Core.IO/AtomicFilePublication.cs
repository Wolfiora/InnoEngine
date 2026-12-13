using System;
using System.IO;
using System.Threading;

namespace Inno.Core.IO;

/// <summary>
/// Owns one flushed file candidate until atomic installation or disposal.
/// </summary>
/// <remarks>
/// Use and dispose on one owner thread. Other threads may signal cancellation but do not own the candidate.
/// </remarks>
public sealed class AtomicFilePublication : IDisposable
{
    private readonly FileSystemRename m_rename = new();
    private readonly string m_candidate;
    private readonly string m_destination;
    private readonly bool m_overwrite;
    private bool m_commitAttempted;
    private bool m_disposed;

    internal AtomicFilePublication(
        string candidate,
        string destination,
        bool overwrite
    ) {
        m_candidate = candidate;
        m_destination = destination;
        m_overwrite = overwrite;
    }

    /// <summary>
    /// Decides cancellation once, then obtains the actual atomic installation result without further cancellation.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancellation before the installation attempt preserves the destination. Cancellation afterward cannot undo it.
    /// </param>
    /// <returns>
    /// True when installation succeeds; false when cancellation wins. Actual filesystem failures throw.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// The owned candidate was already retired.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A commit decision was already made for this candidate.
    /// </exception>
    /// <exception cref="IOException">
    /// Installation failed, or create-only installation succeeded but the filesystem could not retire the candidate.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The host cannot atomically install a file without replacing an existing file.
    /// </exception>
    public bool TryCommit(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_commitAttempted)
        {
            throw new InvalidOperationException("The atomic file publication already has a commit decision.");
        }
        m_commitAttempted = true;
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        m_rename.MoveFile(m_candidate, m_destination, m_overwrite);
        m_disposed = true;
        return true;
    }

    /// <summary>
    /// Retires an unpublished candidate without touching the destination. Repeated successful disposal is harmless.
    /// </summary>
    /// <exception cref="IOException">
    /// The owned candidate could not be deleted.
    /// </exception>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        File.Delete(m_candidate);
        m_disposed = true;
    }
}
