using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Inno.Core.Serialization;

internal readonly partial struct BinarySerializationFormat
{
    internal static int headerSize => GetEncodedStringSize(MAGIC);

    internal byte[] EncodeProjected(
        SerializationNode source,
        List<Replacement> changes,
        int maximumBytes
    ) {
        if (changes.Count == 0) return Encode(source, maximumBytes);

        // All offsets refer to the original immutable tree. Reuse the canonical writer and
        // its bounded blocks, without cloning every affected object and property dictionary.
        int original = checked(headerSize + GetEncodedSize(source));
        int length = original;
        bool shift = false;
        foreach (Replacement change in changes)
        {
            int difference = GetScalarSize(change.value) - GetScalarSize(change.previous);
            if (difference == 0) continue;
            if (change.insideProperty)
            {
                throw new InvalidDataException("A projection cannot resize a nested property block.");
            }
            shift = true;
            length = checked(length + difference);
        }
        if (length > maximumBytes)
        {
            throw new InvalidDataException("The serialization payload exceeds its byte budget.");
        }

        byte[] baseline = Encode(source, original);
        if (shift)
        {
            changes.Sort(static (
                left,
                right
            ) => left.offset.CompareTo(right.offset));
        }
        byte[] result = shift ? new byte[length] : baseline;
        using var stream = new MemoryStream(result, writable: true);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        int cursor = 0;
        foreach (Replacement change in changes)
        {
            if (shift)
            {
                if (cursor > change.offset)
                {
                    throw new InvalidDataException("A projected scalar was written more than once.");
                }
                writer.Write(baseline.AsSpan(cursor, change.offset - cursor));
                cursor = checked(change.offset + sizeof(byte) + GetScalarSize(change.previous));
            }
            else
            {
                stream.Position = change.offset;
            }
            WriteScalar(writer, change.value);
        }
        if (shift)
        {
            writer.Write(baseline.AsSpan(cursor));
        }
        return result;
    }

    internal static int PayloadOffset(int offset) => checked(offset + sizeof(byte) + sizeof(int));

    internal static int MemberOffset(
        int offset,
        ObjectSerializationNode node,
        string name
    ) {
        // WriteNode orders object fields ordinally regardless of their declaration order.
        int position = checked(PayloadOffset(offset) + GetEncodedStringSize(name));
        foreach ((string key, SerializationNode value) in node.values)
        {
            if (string.CompareOrdinal(key, name) < 0)
            {
                position = checked(position + GetEncodedStringSize(key) + GetEncodedSize(value));
            }
        }
        return position;
    }

    internal readonly record struct Replacement(
        int offset,
        object previous,
        object value,
        bool insideProperty
    );
}
