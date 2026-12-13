using System;
using System.IO;
using System.Text;
using Inno.Extensibility.Types;

namespace Inno.Editor.Scene;

internal sealed record SceneElementHistoryData(
    SceneElementKind elementKind,
    Guid sceneID,
    Guid ownerID,
    Guid elementID,
    TypeRef type,
    int beforeIndex,
    int afterIndex,
    bool existsBefore,
    bool existsAfter,
    byte[] beforeState,
    byte[] afterState,
    SceneIncomingReferenceState[] incomingReferences
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write((byte)elementKind);
        writer.Write(sceneID.ToByteArray());
        writer.Write(ownerID.ToByteArray());
        writer.Write(elementID.ToByteArray());
        writer.Write(type.stableID.ToByteArray());
        writer.Write(beforeIndex);
        writer.Write(afterIndex);
        writer.Write(existsBefore);
        writer.Write(existsAfter);
        WriteBytes(writer, beforeState);
        WriteBytes(writer, afterState);
        writer.Write(incomingReferences.Length);
        for (int i = 0; i < incomingReferences.Length; i++)
        {
            SceneIncomingReferenceState reference = incomingReferences[i];
            writer.Write(reference.ownerID.ToByteArray());
            writer.Write(reference.propertyName);
            WriteBytes(writer, reference.data);
        }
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
