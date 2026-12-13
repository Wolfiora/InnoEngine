using System;
using System.IO;

namespace Inno.Editor.Scene;

/// <summary>
/// Reads one neutral payload for a handler invocation, borrowing its bytes until disposal.
/// </summary>
internal sealed class SceneHistoryReader(
    byte[] bytes,
    string kind
) : BinaryReader(new MemoryStream(bytes, writable: false))
{
    internal Guid? ReadOptionalGuid() => ReadBoolean() ? new Guid(ReadBytes(16)) : null;

    internal byte[] ReadPayload(string name)
    {
        int length = ReadInt32();
        if (length < 0 || length > BaseStream.Length - BaseStream.Position)
        {
            throw new InvalidDataException($"Scene {kind} history {name} length is invalid.");
        }

        byte[] payload = ReadBytes(length);
        if (payload.Length != length)
        {
            throw new EndOfStreamException($"Scene {kind} history {name} is truncated.");
        }
        return payload;
    }

    internal int ReadCount(int minimumEntryBytes)
    {
        int count = ReadInt32();
        if (count < 0 || count > (BaseStream.Length - BaseStream.Position) / minimumEntryBytes)
        {
            throw new InvalidDataException($"Scene {kind} history entry count is invalid.");
        }
        return count;
    }

    internal SceneIncomingReferenceState[] ReadIncomingReferences()
    {
        int count = ReadCount(16 + 1 + sizeof(int));
        var references = new SceneIncomingReferenceState[count];
        for (int i = 0; i < references.Length; i++)
        {
            references[i] = new SceneIncomingReferenceState(
                new Guid(ReadBytes(16)),
                ReadString(),
                ReadPayload("incoming reference")
            );
        }
        return references;
    }

    internal void EnsureComplete()
    {
        if (BaseStream.Position != BaseStream.Length)
        {
            throw new InvalidDataException($"Scene {kind} history payload contains trailing data.");
        }
    }
}
