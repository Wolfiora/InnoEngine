using System;
using System.IO;

namespace Inno.Core.Serialization;

/// <summary>
/// Holds an immutable, neutral capture of serialized values without retaining the source object or its generation.
/// </summary>
/// <remarks>
/// Capture again through <see cref="SerializationRegistry.CaptureSnapshot{T}"/> to reuse unchanged values.
/// Readers may share a snapshot across threads. It owns only scalar values, strings and copied binary data,
/// never source instances, metadata, converters or delegates. It is transient and is not a persistence format.
/// </remarks>
public sealed class SerializationSnapshot
{
    private readonly BinarySerializationFormat m_binaryFormat = new();

    internal SerializationSnapshot(
        SerializationNode root,
        Guid converterIdentity
    ) {
        this.root = root;
        this.converterIdentity = converterIdentity;
    }

    /// <summary>
    /// Encodes this capture using the same deterministic binary format as ordinary serialization.
    /// </summary>
    /// <returns>
    /// A new caller-owned byte array; changing it cannot modify this snapshot.
    /// </returns>
    public byte[] ToArray() => m_binaryFormat.Encode(root);

    /// <summary>
    /// Encodes this capture after measuring its payload against a byte budget.
    /// </summary>
    /// <param name="maximumBytes">
    /// The maximum length of the returned payload.
    /// </param>
    /// <returns>
    /// A new caller-owned byte array.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The measured payload exceeds the budget.
    /// </exception>
    public byte[] ToArray(int maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        return m_binaryFormat.Encode(root, maximumBytes);
    }

    /// <summary>
    /// Encodes a fixed-shape projection without changing this snapshot or its cached blocks.
    /// </summary>
    /// <param name="maximumBytes">
    /// Maximum encoded payload size.
    /// </param>
    /// <param name="project">
    /// Projects detached scalar values synchronously during encoding.
    /// </param>
    /// <returns>
    /// A new caller-owned byte array.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The projection does not match the source shape or exceeds the byte budget.
    /// </exception>
    public byte[] ToArray(
        int maximumBytes,
        Action<SerializationSnapshotProjection> project
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        ArgumentNullException.ThrowIfNull(project);
        if (root is not ObjectSerializationNode source)
        {
            throw new InvalidDataException("A snapshot projection requires an object root.");
        }
        var projection = new SerializationSnapshotProjection(source);
        project(projection);
        return projection.Encode(maximumBytes);
    }

    /// <summary>
    /// Streams this capture in the ordinary deterministic binary format without requiring a contiguous complete-output buffer.
    /// </summary>
    /// <param name="destination">
    /// The writable caller-owned stream, which remains open.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The destination is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The destination cannot be written.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination rejects a write; its partial bytes remain the caller's responsibility.
    /// </exception>
    /// <remarks>
    /// Immutable keyed objects may retain canonical encoded blocks of at most 64 KiB each. Larger
    /// objects remain streamed, and cached bytes never contain source objects or generation references.
    /// </remarks>
    public void WriteTo(Stream destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!destination.CanWrite)
        {
            throw new ArgumentException("A writable serialization destination is required.", nameof(destination));
        }
        m_binaryFormat.WriteTo(destination, root);
    }

    internal Guid converterIdentity { get; }
    internal SerializationNode root { get; }
}
