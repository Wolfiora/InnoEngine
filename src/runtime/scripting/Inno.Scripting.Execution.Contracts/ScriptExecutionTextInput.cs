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
}
