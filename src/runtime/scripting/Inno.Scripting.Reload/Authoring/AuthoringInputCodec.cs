using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Transfers an editor asset's identity, canonical path and raw property bytes on either worker channel.
/// </summary>
public readonly struct AuthoringInputCodec
{
    private const int HEADER_SIZE = 32 + sizeof(int);
    private const byte TOO_LARGE = 1;

    /// <summary>
    /// Encodes a requested asset without expanding binary properties into Base64.
    /// </summary>
    /// <param name="input">
    /// Frozen properties, or null for an unknown address.
    /// </param>
    /// <returns>
    /// A bounded message, empty for a miss or a single rejection byte when the asset exceeds the limit.
    /// </returns>
    public byte[] Encode(AuthoringDependency? input)
    {
        if (input is null) return [];
        int length = Encoding.UTF8.GetByteCount(input.path);
        if (input.properties.Length > ScriptExecutionChannel.MESSAGE_LIMIT - HEADER_SIZE - length)
        {
            return [TOO_LARGE];
        }
        var data = new byte[HEADER_SIZE + length + input.properties.Length];
        input.persistentID.TryWriteBytes(data);
        input.typeID.TryWriteBytes(data.AsSpan(16));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(32), length);
        Encoding.UTF8.GetBytes(input.path, data.AsSpan(HEADER_SIZE));
        input.properties.CopyTo(data, HEADER_SIZE + length);
        return data;
    }

    /// <summary>
    /// Restores one detached input. Oversized inputs fail inside the operation while the worker remains connected.
    /// </summary>
    /// <param name="data">
    /// The complete input reply.
    /// </param>
    /// <returns>
    /// Detached properties, or null when the host has no matching asset.
    /// </returns>
    public AuthoringDependency? Decode(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return null;
        if (data is [TOO_LARGE])
        {
            throw new InvalidDataException("The editor asset exceeds the 64 MiB transfer limit.");
        }
        if (data.Length is < HEADER_SIZE or > ScriptExecutionChannel.MESSAGE_LIMIT)
        {
            throw new InvalidDataException("Invalid editor asset size.");
        }
        int length = BinaryPrimitives.ReadInt32LittleEndian(data[32..]);
        if (length <= 0 || length > data.Length - HEADER_SIZE)
        {
            throw new InvalidDataException("Invalid editor asset path length.");
        }
        return new AuthoringDependency(
            new Guid(data[..16]),
            new Guid(data[16..32]),
            Encoding.UTF8.GetString(data.Slice(HEADER_SIZE, length)),
            data[(HEADER_SIZE + length)..].ToArray()
        );
    }
}
