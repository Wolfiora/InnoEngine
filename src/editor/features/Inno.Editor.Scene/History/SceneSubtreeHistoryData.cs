using System;
using System.IO;
using System.Text;

namespace Inno.Editor.Scene;

internal sealed record SceneSubtreeHistoryData(
    Guid sceneID,
    Guid rootID,
    Guid? parentID,
    int siblingIndex,
    bool existsBefore,
    bool existsAfter,
    byte[] subtree,
    SceneIncomingReferenceState[] incomingReferences,
    Guid? selectedBefore,
    Guid? selectedAfter
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(sceneID.ToByteArray());
        writer.Write(rootID.ToByteArray());
        WriteGuid(writer, parentID);
        writer.Write(siblingIndex);
        writer.Write(existsBefore);
        writer.Write(existsAfter);
        WriteBytes(writer, subtree);
        writer.Write(incomingReferences.Length);
        for (int i = 0; i < incomingReferences.Length; i++)
        {
            SceneIncomingReferenceState reference = incomingReferences[i];
            writer.Write(reference.ownerID.ToByteArray());
            writer.Write(reference.propertyName);
            WriteBytes(writer, reference.data);
        }
        WriteGuid(writer, selectedBefore);
        WriteGuid(writer, selectedAfter);
        writer.Flush();
        return stream.ToArray();
    }

    internal static SceneSubtreeHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "subtree");
        var sceneID = new Guid(reader.ReadBytes(16));
        var rootID = new Guid(reader.ReadBytes(16));
        Guid? parentID = reader.ReadOptionalGuid();
        int siblingIndex = reader.ReadInt32();
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        byte[] subtree = reader.ReadPayload("subtree");
        SceneIncomingReferenceState[] references = reader.ReadIncomingReferences();
        Guid? selectedBefore = reader.ReadOptionalGuid();
        Guid? selectedAfter = reader.ReadOptionalGuid();
        reader.EnsureComplete();
        return new SceneSubtreeHistoryData(
            sceneID,
            rootID,
            parentID,
            siblingIndex,
            existsBefore,
            existsAfter,
            subtree,
            references,
            selectedBefore,
            selectedAfter
        );
    }

    private static void WriteBytes(
        BinaryWriter writer,
        byte[] bytes
    ) {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteGuid(
        BinaryWriter writer,
        Guid? value
    ) {
        writer.Write(value.HasValue);
        if (value.HasValue)
        {
            writer.Write(value.Value.ToByteArray());
        }
    }
}
