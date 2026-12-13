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

    private void WritePlacements(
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
