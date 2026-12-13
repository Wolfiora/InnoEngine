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

    private void WriteBytes(
        BinaryWriter writer,
        byte[] bytes
    ) {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    private void WriteGuid(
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
