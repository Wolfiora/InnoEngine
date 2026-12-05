using System;
using System.IO;
using System.Threading;

namespace Inno.Core.IO;

/// <summary>
/// Provides durable same-directory file replacement without exposing partial destination content.
/// </summary>
public static class AtomicFile
{
    private const string C_CANDIDATE_MARKER = ".staging-";

    /// <summary>
    /// Recognizes the reserved temporary file names created by atomic byte publication.
    /// </summary>
    /// <param name="path">
    /// The file name or path to inspect without opening the file.
    /// </param>
    /// <returns>
    /// True for a nonempty destination name followed by the reserved marker and a complete hexadecimal operation identity.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The path is null.
    /// </exception>
    /// <remarks>
    /// Recognition excludes transient payloads from source discovery. It does not establish ownership or authorize deletion.
    /// </remarks>
    public static bool IsCandidatePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
        int marker = name.Length - C_CANDIDATE_MARKER.Length - 32;
        return marker > 0 && name.Slice(marker, C_CANDIDATE_MARKER.Length).SequenceEqual(C_CANDIDATE_MARKER)
               && Guid.TryParseExact(name[(marker + C_CANDIDATE_MARKER.Length)..], "N", out _);
    }

    /// <summary>
    /// Writes a complete byte payload and atomically installs it at the destination.
    /// </summary>
    /// <param name="path">
    /// The destination file path.
    /// </param>
    /// <param name="data">
    /// The complete file payload.
    /// </param>
    /// <param name="overwrite">
    /// Whether an existing destination may be replaced; false atomically rejects name collisions.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The destination path is invalid or does not lexically name a file.
    /// </exception>
    /// <exception cref="IOException">
    /// Staging, publication, or cleanup fails, the destination is an existing directory or already
    /// exists in create-only mode, or the filesystem cannot atomically publish a complete file. No
    /// copy fallback exposes partial content.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The host does not provide an atomic create-only filesystem primitive.
    /// </exception>
    public static void WriteAllBytes(
        string path,
        ReadOnlySpan<byte> data,
        bool overwrite = true
    ) => WriteAllBytes(path, data, overwrite, CancellationToken.None);

    /// <summary>
    /// Stages the bytes and checks cancellation before atomically installing the complete file.
    /// </summary>
    /// <param name="path">
    /// The destination path.
    /// </param>
    /// <param name="data">
    /// The complete file payload.
    /// </param>
    /// <param name="overwrite">
    /// Whether an existing destination may be replaced.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation checked before staging and at the publication boundary. Cancellation after publication does not undo it.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The destination path is invalid or does not lexically name a file.
    /// </exception>
    /// <exception cref="IOException">
    /// Staging, publication, or cleanup fails, including when the destination is an existing directory.
    /// </exception>
    public static void WriteAllBytes(
        string path,
        ReadOnlySpan<byte> data,
        bool overwrite,
        CancellationToken cancellationToken
    ) {
        using AtomicFilePublication publication = StageBytes(path, data, overwrite, cancellationToken);
        if (!publication.TryCommit(cancellationToken))
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>
    /// Flushes a complete same-directory candidate without changing the destination.
    /// </summary>
    /// <param name="path">
    /// The destination path.
    /// </param>
    /// <param name="data">
    /// The complete file payload.
    /// </param>
    /// <param name="overwrite">
    /// Whether publication may replace an existing destination.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation checked before allocating filesystem resources.
    /// </param>
    /// <returns>
    /// An owned candidate that the caller must dispose, even if it is not committed.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Cancellation was requested before staging.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination is an existing directory or the complete candidate could not be staged.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The destination path is invalid or does not lexically name a file.
    /// </exception>
    /// <remarks>
    /// The caller must control the candidate's parent directory until disposal.
    /// </remarks>
    public static AtomicFilePublication StageBytes(
        string path,
        ReadOnlySpan<byte> data,
        bool overwrite = true,
        CancellationToken cancellationToken = default
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        string destination = NormalizeFileDestination(path);
        string candidate = destination + C_CANDIDATE_MARKER + Guid.NewGuid().ToString("N");
        bool ownsCandidate = false;
        try
        {
            using (var stream = new FileStream(
                candidate,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                32 * 1024,
                FileOptions.WriteThrough
            )) {
                ownsCandidate = true;
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            return new AtomicFilePublication(candidate, destination, overwrite);
        }
        catch (Exception stagingFailure) when (ownsCandidate)
        {
            try
            {
                File.Delete(candidate);
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(stagingFailure, cleanupFailure);
            }
            throw;
        }
    }

    /// <summary>
    /// Atomically installs an existing same-directory candidate file.
    /// </summary>
    /// <param name="source">
    /// The complete candidate file beside the destination.
    /// </param>
    /// <param name="destination">
    /// The destination file path beside the candidate.
    /// </param>
    /// <param name="overwrite">
    /// Whether an existing destination may be replaced; false never overwrites an external creator.
    /// </param>
    /// <exception cref="IOException">
    /// Publication fails, create-only mode finds an existing destination, or candidate retirement
    /// fails after the complete destination has been published.
    /// </exception>
    /// <exception cref="PlatformNotSupportedException">
    /// The host does not provide an atomic create-only filesystem primitive.
    /// </exception>
    /// <remarks>
    /// A failed create-only publication preserves the candidate. After successful publication the
    /// candidate is removed; a subsequent cleanup failure reports that the complete target exists.
    /// Unix create-only publication requires same-directory hard-link support. The caller must own
    /// the candidate and parent directory until the operation completes.
    /// </remarks>
    public static void Install(
        string source,
        string destination,
        bool overwrite = true
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        string candidate = Path.GetFullPath(source);
        string target = NormalizeDestination(destination);
        if (!File.Exists(candidate))
        {
            throw new FileNotFoundException("The atomic file candidate does not exist.", candidate);
        }
        if (string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The atomic file candidate and destination must be different paths.", nameof(source));
        }

        string candidateDirectory = Path.GetDirectoryName(candidate)!;
        string targetDirectory = Path.GetDirectoryName(target)!;
        if (!string.Equals(candidateDirectory, targetDirectory, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Atomic file installation requires the candidate and destination to share a directory.",
                nameof(source)
            );
        }

        FileSystemRename.MoveFile(candidate, target, overwrite);
    }

    private static string NormalizeDestination(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string destination = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(destination);
        if (string.IsNullOrEmpty(directory))
        {
            throw new IOException($"File path '{destination}' has no owning directory.");
        }
        Directory.CreateDirectory(directory);
        return destination;
    }

    private static string NormalizeFileDestination(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string destination = Path.GetFullPath(path);
        if (Path.EndsInDirectorySeparator(path)
            || Path.EndsInDirectorySeparator(destination)
            || string.IsNullOrEmpty(Path.GetFileName(destination))
        ) {
            throw new ArgumentException("An atomic file destination must name a file.", nameof(path));
        }
        if (Directory.Exists(destination))
        {
            throw new IOException($"The atomic file destination '{destination}' is a directory.");
        }
        return NormalizeDestination(destination);
    }
}
