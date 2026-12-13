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

    internal static SceneDocumentHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "document");
        bool existsBefore = reader.ReadBoolean();
        bool existsAfter = reader.ReadBoolean();
        Guid? activeBefore = reader.ReadOptionalGuid();
        Guid? activeAfter = reader.ReadOptionalGuid();
        Guid? selectedBefore = reader.ReadOptionalGuid();
        Guid? selectedAfter = reader.ReadOptionalGuid();
        EditorSceneWorkspace.SceneDocumentSnapshot snapshot = ReadSnapshot(reader);
        reader.EnsureComplete();
        return new SceneDocumentHistoryData(
            existsBefore,
            existsAfter,
            snapshot,
            activeBefore,
            activeAfter,
            selectedBefore,
            selectedAfter
        );
    }

    private static EditorSceneWorkspace.SceneDocumentSnapshot ReadSnapshot(SceneHistoryReader reader)
    {
        var sceneID = new Guid(reader.ReadBytes(16));
        byte[] payload = reader.ReadPayload("scene");
        string sourcePath = reader.ReadString();
        var sourceAssetID = new Guid(reader.ReadBytes(16));
        byte[] savedHash = reader.ReadPayload("saved hash");
        bool isDirty = reader.ReadBoolean();
        int sceneIndex = reader.ReadInt32();
        return new EditorSceneWorkspace.SceneDocumentSnapshot(
            sceneID,
            payload,
            sourcePath,
            sourceAssetID,
            savedHash,
            isDirty,
            sceneIndex
        );
    }

    private static void WriteSnapshot(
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
