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

    internal static SceneElementHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "element");
        SceneElementKind elementKind = (SceneElementKind)reader.ReadByte();
        if (!Enum.IsDefined(elementKind))
        {
            throw new InvalidDataException($"Unknown scene element history kind '{elementKind}'.");
        }
        var sceneID = new Guid(reader.ReadBytes(16));
        var ownerID = new Guid(reader.ReadBytes(16));
        var elementID = new Guid(reader.ReadBytes(16));
        var type = new TypeRef(new Guid(reader.ReadBytes(16)));
        int beforeIndex = reader.ReadInt32();
        int afterIndex = reader.ReadInt32();
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        byte[] beforeState = reader.ReadPayload("before state");
        byte[] afterState = reader.ReadPayload("after state");
        SceneIncomingReferenceState[] references = reader.ReadIncomingReferences();
        reader.EnsureComplete();
        return new SceneElementHistoryData(
            elementKind,
            sceneID,
            ownerID,
            elementID,
            type,
            beforeIndex,
            afterIndex,
            existsBefore,
            existsAfter,
            beforeState,
            afterState,
            references
        );
    }

    private static void WriteBytes(
        BinaryWriter writer,
        byte[] bytes
    ) {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}
