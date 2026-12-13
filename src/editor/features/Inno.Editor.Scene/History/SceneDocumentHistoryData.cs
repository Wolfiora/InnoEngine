using System;
using System.IO;
using System.Text;

namespace Inno.Editor.Scene;

internal sealed record SceneDocumentHistoryData(
    bool existsBefore,
    bool existsAfter,
    EditorSceneWorkspace.SceneDocumentSnapshot snapshot,
    Guid? activeBefore,
    Guid? activeAfter,
    Guid? selectedBefore,
    Guid? selectedAfter
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(existsBefore);
        writer.Write(existsAfter);
        WriteGuid(writer, activeBefore);
        WriteGuid(writer, activeAfter);
        WriteGuid(writer, selectedBefore);
        WriteGuid(writer, selectedAfter);
        WriteSnapshot(writer, snapshot);
        writer.Flush();
        return stream.ToArray();
    }

    private void WriteSnapshot(
        BinaryWriter writer,
        EditorSceneWorkspace.SceneDocumentSnapshot snapshot
    ) {
        writer.Write(snapshot.sceneID.ToByteArray());
        writer.Write(snapshot.payload.Length);
        writer.Write(snapshot.payload);
        writer.Write(snapshot.sourcePath);
        writer.Write(snapshot.sourceAssetID.ToByteArray());
        writer.Write(snapshot.savedHash.Length);
        writer.Write(snapshot.savedHash);
        writer.Write(snapshot.isDirty);
        writer.Write(snapshot.sceneIndex);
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
