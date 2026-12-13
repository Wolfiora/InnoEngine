using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Inno.Editor.Scene;

internal sealed record SceneScalarHistoryData(
    Guid targetID,
    SceneScalarKind scalarKind,
    string before,
    string after,
    long timestamp
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(targetID.ToByteArray());
        writer.Write((byte)scalarKind);
        writer.Write(before);
        writer.Write(after);
        writer.Write(timestamp);
        writer.Flush();
        return stream.ToArray();
    }

    internal static SceneScalarHistoryData Create(
        Guid targetID,
        SceneScalarKind scalarKind,
        string before,
        string after
    ) => new(targetID, scalarKind, before, after, Stopwatch.GetTimestamp());

    internal static SceneScalarHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "scalar");
        var targetID = new Guid(reader.ReadBytes(16));
        SceneScalarKind scalarKind = (SceneScalarKind)reader.ReadByte();
        if (!Enum.IsDefined(scalarKind))
        {
            throw new InvalidDataException($"Unknown scene scalar history kind '{scalarKind}'.");
        }
        string before = reader.ReadString();
        string after = reader.ReadString();
        long timestamp = reader.ReadInt64();
        reader.EnsureComplete();
        return new SceneScalarHistoryData(targetID, scalarKind, before, after, timestamp);
    }
}
