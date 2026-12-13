using System;
using System.Buffers.Binary;
using System.IO;

namespace Inno.Scripting.Execution;

/// <summary>
/// Describes the active text control at the end of a worker frame in logical viewport coordinates.
/// </summary>
/// <param name="control">
/// Transient control token scoped to this worker generation and world.
/// </param>
/// <param name="x">
/// Horizontal caret position.
/// </param>
/// <param name="y">
/// Vertical caret position.
/// </param>
/// <param name="width">
/// Positive caret width.
/// </param>
/// <param name="height">
/// Positive text line height.
/// </param>
public sealed record ScriptExecutionTextInput(
    int control,
    float x,
    float y,
    float width,
    float height
) {
    internal const int SIZE = sizeof(int) + 4 * sizeof(float);

    internal void Write(Span<byte> bytes)
    {
        BinaryPrimitives.WriteInt32LittleEndian(bytes, control);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[4..], x);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[8..], y);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[12..], width);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[16..], height);
    }

    internal static ScriptExecutionTextInput? Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return null;
        }
        if (bytes.Length != SIZE)
        {
            throw new InvalidDataException("Invalid text input payload length.");
        }
        var request = new ScriptExecutionTextInput(
            BinaryPrimitives.ReadInt32LittleEndian(bytes),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[8..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[12..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[16..])
        );
        if (request.control <= 0 || !float.IsFinite(request.x) || !float.IsFinite(request.y)
            || !float.IsFinite(request.width) || !float.IsFinite(request.height)
            || request.width <= 0 || request.height <= 0
        ) {
            throw new InvalidDataException("Invalid text control or caret rectangle.");
        }
        return request;
    }
}
