using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// A neutral byte artifact emitted by an Editor action without exposing its filesystem path to a transport.
/// </summary>
public sealed class EditorActionArtifact
{
    private const int C_MAX_BUFFER_BYTES = 512 * 1024;
    private readonly byte[]? m_data;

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
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        this.mediaType = mediaType;
        this.byteCount = bytes.Length;
        m_data = bytes.Length <= C_MAX_BUFFER_BYTES ? bytes.ToArray() : null;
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
    /// Gets the buffered bytes, or an empty span when not buffered.
    /// </summary>
    public ReadOnlySpan<byte> bytes => m_data;
}
