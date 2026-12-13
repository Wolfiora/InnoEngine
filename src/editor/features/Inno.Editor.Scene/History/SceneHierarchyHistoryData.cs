using System;
using System.IO;

namespace Inno.Editor.Scene;

internal sealed record SceneHierarchyHistoryData(
    SceneObjectPlacement[] before,
    SceneObjectPlacement[] after,
    Guid selectedID
) {
    internal byte[] Encode()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(selectedID.ToByteArray());
        WritePlacements(writer, before);
        WritePlacements(writer, after);
        writer.Flush();
        return stream.ToArray();
    }

    internal static SceneHierarchyHistoryData Decode(ReadOnlySpan<byte> bytes)
    {
        using var reader = new SceneHistoryReader(bytes.ToArray(), "hierarchy");
        var selectedID = new Guid(reader.ReadBytes(16));
        SceneObjectPlacement[] before = ReadPlacements(reader);
        SceneObjectPlacement[] after = ReadPlacements(reader);
        reader.EnsureComplete();
        return new SceneHierarchyHistoryData(before, after, selectedID);
    }

    private static SceneObjectPlacement[] ReadPlacements(SceneHistoryReader reader)
    {
        int count = reader.ReadCount(2 * 16 + sizeof(bool) + sizeof(int));
        var placements = new SceneObjectPlacement[count];
        for (int i = 0; i < placements.Length; i++)
        {
            var sceneID = new Guid(reader.ReadBytes(16));
            var objectID = new Guid(reader.ReadBytes(16));
            Guid? parentID = reader.ReadOptionalGuid();
            placements[i] = new SceneObjectPlacement(sceneID, objectID, parentID, reader.ReadInt32());
        }
        return placements;
    }

    private static void WritePlacements(
        BinaryWriter writer,
        SceneObjectPlacement[] placements
    ) {
        writer.Write(placements.Length);
        for (int i = 0; i < placements.Length; i++)
        {
            SceneObjectPlacement placement = placements[i];
            writer.Write(placement.sceneID.ToByteArray());
            writer.Write(placement.objectID.ToByteArray());
            writer.Write(placement.parentID.HasValue);
            if (placement.parentID.HasValue)
            {
                writer.Write(placement.parentID.Value.ToByteArray());
            }
            writer.Write(placement.siblingIndex);
        }
    }
}

internal readonly record struct SceneObjectPlacement(
    Guid sceneID,
    Guid objectID,
    Guid? parentID,
    int siblingIndex
);
