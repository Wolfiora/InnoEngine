using System;
using System.IO;
using System.Text;

namespace Inno.Editor.Assets;

internal sealed record AssetHistoryData(
    AssetHistoryOperationKind operationKind,
    string sourcePath,
    string targetPath,
    bool isDirectory,
    byte[] archive
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)operationKind);
        writer.Write(sourcePath);
        writer.Write(targetPath);
        writer.Write(isDirectory);
        writer.Write(archive.Length);
        writer.Write(archive);
        writer.Flush();
        return stream.ToArray();
    }
}
