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
    internal SceneScalarHistoryData(
        Guid targetID,
        SceneScalarKind scalarKind,
        string before,
        string after
    ) : this(targetID, scalarKind, before, after, Stopwatch.GetTimestamp()) {}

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
}
