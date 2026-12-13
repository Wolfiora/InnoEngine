using System;
using System.IO;

namespace Inno.Editor.Scene;

internal readonly record struct SceneOrderHistoryData(
    Guid sceneID,
    int beforeIndex,
    int afterIndex
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(sceneID.ToByteArray());
        writer.Write(beforeIndex);
        writer.Write(afterIndex);
        writer.Flush();
        return stream.ToArray();
    }
}
