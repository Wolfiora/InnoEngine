using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Inno.Editor.Scene;

internal sealed record ScenePropertyHistoryData(
    Guid targetID,
    string propertyName,
    ScenePropertyValueDelta[] deltas,
    long timestamp
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(targetID.ToByteArray());
        writer.Write(propertyName);
        writer.Write(deltas.Length);
        for (int index = 0; index < deltas.Length; index++)
        {
            ScenePropertyValueDelta delta = deltas[index];
            writer.Write(delta.propertyName);
            WriteBytes(writer, delta.before);
            WriteBytes(writer, delta.after);
        }
        writer.Write(timestamp);
        writer.Flush();
        return stream.ToArray();
    }

    internal static ScenePropertyHistoryData Create(
        Guid targetID,
        string propertyName,
        IReadOnlyList<ScenePropertyValueDelta> deltas
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(deltas);
        if (deltas.Count == 0)
        {
            throw new ArgumentException("A scene property history change requires at least one delta.", nameof(deltas));
        }
        return new ScenePropertyHistoryData(targetID, propertyName, [.. deltas], Stopwatch.GetTimestamp());
    }

    internal static ScenePropertyHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "property");
        var targetID = new Guid(reader.ReadBytes(16));
        string propertyName = reader.ReadString();
        int count = reader.ReadCount(1 + 2 * sizeof(int));
        if (count == 0)
        {
            throw new InvalidDataException("Scene property history delta count is invalid.");
        }
        var deltas = new ScenePropertyValueDelta[count];
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            string affectedProperty = reader.ReadString();
            if (string.IsNullOrWhiteSpace(affectedProperty) || !names.Add(affectedProperty))
            {
                throw new InvalidDataException("Scene property history contains an invalid or duplicate property name.");
            }
            deltas[index] = new ScenePropertyValueDelta(
                affectedProperty,
                reader.ReadPayload($"{affectedProperty} before"),
                reader.ReadPayload($"{affectedProperty} after")
            );
        }
        long timestamp = reader.ReadInt64();
        reader.EnsureComplete();
        return new ScenePropertyHistoryData(targetID, propertyName, deltas, timestamp);
    }

    private static void WriteBytes(
        BinaryWriter writer,
        byte[] bytes
    ) {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}

internal sealed record ScenePropertyValueDelta(
    string propertyName,
    byte[] before,
    byte[] after
);
