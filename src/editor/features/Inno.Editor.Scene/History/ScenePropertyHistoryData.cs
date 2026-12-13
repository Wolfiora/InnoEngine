using System;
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
    internal ScenePropertyHistoryData(
        Guid targetID,
        string propertyName,
        ScenePropertyValueDelta[] deltas
    ) : this(targetID, propertyName, deltas, Stopwatch.GetTimestamp())
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        ArgumentNullException.ThrowIfNull(deltas);
        if (deltas.Length == 0)
        {
            throw new ArgumentException("A scene property history change requires at least one delta.", nameof(deltas));
        }
    }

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

    private void WriteBytes(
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
