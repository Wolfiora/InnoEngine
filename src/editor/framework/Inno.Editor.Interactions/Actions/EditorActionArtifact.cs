using System;
using System.Threading;

namespace Inno.Editor.Interactions;

/// <summary>
/// A neutral byte artifact emitted by an Editor action without exposing its filesystem path to a transport.
/// </summary>
public sealed class EditorActionArtifact
{
    // This bounds the action's encoded result. Transport applies its separate frame and queue budgets.
    private const int C_MAX_BUFFER_BYTES = 16 * 1024 * 1024;
    private readonly bool m_transferable;
    private byte[]? m_data;

    /// <summary>
    /// Captures artifact metadata and copies bytes only when they fit the in-memory artifact budget.
    /// </summary>
    /// <param name="mediaType">
    /// The media type of the encoded bytes.
    /// </param>
    /// <param name="bytes">
    /// Encoded source bytes, borrowed for this call only.
    /// </param>
    public EditorActionArtifact(
        string mediaType,
        ReadOnlySpan<byte> bytes
    ) : this(mediaType, bytes.Length, bytes.Length <= C_MAX_BUFFER_BYTES ? bytes.ToArray() : null) {}

    private EditorActionArtifact(
        string mediaType,
        int byteCount,
        byte[]? data,
        bool transferable = false
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        this.mediaType = mediaType;
        this.byteCount = byteCount;
        m_data = data;
        m_transferable = transferable;
    }

    /// <summary>
    /// Gets the media type of the encoded bytes.
    /// </summary>
    public string mediaType { get; }

    /// <summary>
    /// Gets the byte count, including when the bytes did not fit the in-memory budget.
    /// </summary>
    public int byteCount { get; }

    /// <summary>
    /// Borrows the buffered bytes from this artifact, or an empty span when not buffered or already transferred.
    /// </summary>
    public ReadOnlySpan<byte> bytes => Volatile.Read(ref m_data);

    /// <summary>
    /// Transfers an owned buffer to its consumer, leaving only metadata in the source artifact.
    /// A copy-backed artifact can be shared, so this method returns that artifact unchanged.
    /// </summary>
    /// <returns>
    /// A readable artifact, or null if the buffer was not available.
    /// </returns>
    public EditorActionArtifact? TakeBufferedBytes()
    {
        if (!m_transferable)
        {
            return bytes.IsEmpty ? null : this;
        }
        byte[]? data = Interlocked.Exchange(ref m_data, null);
        return data is { Length: > 0 } ? new EditorActionArtifact(mediaType, byteCount, data) : null;
    }

    /// <summary>
    /// Releases an unconsumed owned buffer while retaining its metadata. Copy-backed artifacts are unaffected.
    /// </summary>
    public void DiscardBufferedBytes()
    {
        if (m_transferable)
        {
            _ = Interlocked.Exchange(ref m_data, null);
        }
    }

    /// <summary>
    /// Transfers one encoded array to a single-consumer artifact without copying it when it fits the in-memory limit.
    /// </summary>
    /// <param name="mediaType">
    /// The media type of the encoded bytes.
    /// </param>
    /// <param name="bytes">
    /// The array relinquished by the caller. The caller must not mutate it after this call.
    /// </param>
    /// <returns>
    /// The artifact, or its metadata alone if the array exceeds the limit.
    /// </returns>
    public static EditorActionArtifact FromOwnedBytes(
        string mediaType,
        byte[] bytes
    ) {
        ArgumentNullException.ThrowIfNull(bytes);
        return new EditorActionArtifact(mediaType, bytes.Length, bytes.Length <= C_MAX_BUFFER_BYTES ? bytes : null, transferable: true);
    }
}
