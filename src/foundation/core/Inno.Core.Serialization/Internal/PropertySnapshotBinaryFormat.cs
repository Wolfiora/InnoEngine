using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Inno.Core.Serialization;

internal readonly struct PropertySnapshotBinaryFormat
{
    private const string MAGIC = "INNO-PROPERTY-SNAPSHOT-CURRENT";

    internal byte[] Encode(IReadOnlyList<KeyValuePair<string, SerializationNode>> members)
    {
        var binaryFormat = new BinarySerializationFormat();
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(MAGIC);
        writer.Write(members.Count);
        foreach (KeyValuePair<string, SerializationNode> member in members)
        {
            byte[] data = binaryFormat.Encode(member.Value);
            writer.Write(member.Key);
            writer.Write(data.Length);
            writer.Write(data);
        }
        writer.Flush();
        return stream.ToArray();
    }

    internal byte[] Encode(IReadOnlyList<SerializationPropertySnapshot> snapshots)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(MAGIC);
        writer.Write(snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            SerializationPropertySnapshot snapshot = snapshots[i];
            writer.Write(snapshot.name);
            writer.Write(snapshot.data.Length);
            writer.Write(snapshot.dataSpan);
        }
        writer.Flush();
        return stream.ToArray();
    }

    internal IReadOnlyList<SerializationPropertySnapshot> Decode(ReadOnlySpan<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
        string magic = reader.ReadString();
        if (!string.Equals(magic, MAGIC, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Invalid property snapshot magic '{magic}'.");
        }
        int count = reader.ReadInt32();
        if (count < 0)
        {
            throw new InvalidDataException("Property snapshot count cannot be negative.");
        }
        var snapshots = new SerializationPropertySnapshot[count];
        for (int i = 0; i < count; i++)
        {
            string name = reader.ReadString();
            int length = reader.ReadInt32();
            if (length < 0 || length > stream.Length - stream.Position)
            {
                throw new InvalidDataException($"Property snapshot '{name}' length is invalid.");
            }
            byte[] data = reader.ReadBytes(length);
            if (data.Length != length)
            {
                throw new EndOfStreamException($"Property snapshot '{name}' is truncated.");
            }
            snapshots[i] = new SerializationPropertySnapshot(name, typeof(object), data);
        }
        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException("Property snapshot data contains trailing bytes.");
        }
        return snapshots;
    }

    internal static int MemberOffset(
        int offset,
        PropertyDataCapture state,
        string name
    ) {
        // Property blocks preserve declaration order and prefix every value with its own binary header.
        int position = checked(offset + BinarySerializationFormat.GetEncodedStringSize(MAGIC) + sizeof(int));
        foreach ((string key, SerializationNode node) in state.members)
        {
            position = checked(position + BinarySerializationFormat.GetEncodedStringSize(key)
                               + sizeof(int) + BinarySerializationFormat.headerSize);
            if (key == name) return position;
            position = checked(position + BinarySerializationFormat.GetEncodedSize(node));
        }
        throw new InvalidDataException($"Missing property '{name}'.");
    }
}
