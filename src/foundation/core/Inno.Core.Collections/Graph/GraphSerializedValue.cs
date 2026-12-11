using System;

namespace Inno.Core.Collections;

/// <summary>
/// Stores one graph property as backend-neutral Inno serialization bytes.
/// </summary>
public sealed class GraphSerializedValue
{
    private readonly byte[] m_data;

    /// <summary>
    /// Creates a graph value from one complete native serialization payload.
    /// </summary>
    /// <param name="data">
    /// Bytes produced by the common Inno serialization pipeline.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when the payload is empty.
    /// </exception>
    public GraphSerializedValue(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            throw new ArgumentException("A graph value payload cannot be empty.", nameof(data));
        }
        m_data = data.ToArray();
    }

    /// <summary>
    /// Gets an immutable view of the native serialized value.
    /// </summary>
    public ReadOnlyMemory<byte> data => m_data;

    /// <summary>
    /// Creates an independent copy of the neutral value.
    /// </summary>
    /// <returns>
    /// A graph value that shares no mutable byte storage.
    /// </returns>
    public GraphSerializedValue Clone() => new(m_data);

    /// <summary>
    /// Copies the native payload for persistence or reload-safe history.
    /// </summary>
    /// <returns>
    /// A new byte array containing the complete native value.
    /// </returns>
    public byte[] ToArray() => (byte[])m_data.Clone();
}
