using System;
using System.Buffers.Binary;

namespace Inno.Scripting.Execution;

/// <summary>
/// Carries a Scene camera gesture separately from the input consumed by the Play world.
/// </summary>
/// <param name="panX">
/// Horizontal drag as a fraction of the Scene viewport height.
/// </param>
/// <param name="panY">
/// Vertical drag as a fraction of the Scene viewport height.
/// </param>
/// <param name="zoom">
/// Logical wheel steps at the sampled pointer.
/// </param>
/// <param name="anchorX">
/// Normalized horizontal pointer position from the left of the displayed Scene.
/// </param>
/// <param name="anchorY">
/// Normalized vertical pointer position from the top of the displayed Scene.
/// </param>
/// <param name="focus">
/// The exact object to frame in the addressed world, or the default value for no framing request.
/// </param>
public readonly record struct ScriptExecutionSceneNavigation(
    float panX,
    float panY,
    float zoom,
    float anchorX = 0.5f,
    float anchorY = 0.5f,
    ScriptExecutionSceneTarget focus = default
) {
    /// <summary>
    /// Limits each axis and zoom to a bounded amount per exchange.
    /// </summary>
    public const float LIMIT = 16f;

    private const int FOCUS_OFFSET = 5 * sizeof(float);
    private const int RUNTIME_OFFSET = FOCUS_OFFSET + 16;
    internal const int SIZE = RUNTIME_OFFSET + sizeof(int);

    internal bool isValid
        => MathF.Abs(panX) <= LIMIT && MathF.Abs(panY) <= LIMIT && MathF.Abs(zoom) <= LIMIT
           && anchorX is >= 0f and <= 1f && anchorY is >= 0f and <= 1f
           && (focus == default || focus.persistentID != Guid.Empty && focus.runtimeID > 0);

    internal void Write(Span<byte> bytes)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes, panX);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[sizeof(float)..], panY);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[(2 * sizeof(float))..], zoom);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[(3 * sizeof(float))..], anchorX);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[(4 * sizeof(float))..], anchorY);
        focus.persistentID.TryWriteBytes(bytes[FOCUS_OFFSET..RUNTIME_OFFSET]);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[RUNTIME_OFFSET..], focus.runtimeID);
    }

    internal static ScriptExecutionSceneNavigation Read(ReadOnlySpan<byte> bytes)
        => new(
            BinaryPrimitives.ReadSingleLittleEndian(bytes),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[sizeof(float)..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[(2 * sizeof(float))..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[(3 * sizeof(float))..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[(4 * sizeof(float))..]),
            new ScriptExecutionSceneTarget(
                new Guid(bytes[FOCUS_OFFSET..RUNTIME_OFFSET]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[RUNTIME_OFFSET..])
            )
        );
}
