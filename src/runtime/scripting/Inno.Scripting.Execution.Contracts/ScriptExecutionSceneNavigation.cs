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
/// Logical wheel steps, centered in the Scene viewport.
/// </param>
public readonly record struct ScriptExecutionSceneNavigation(
    float panX,
    float panY,
    float zoom
) {
    /// <summary>
    /// Limits each axis and zoom to a bounded amount per exchange.
    /// </summary>
    public const float LIMIT = 16f;

    internal const int SIZE = 3 * sizeof(float);

    internal bool isValid => MathF.Abs(panX) <= LIMIT && MathF.Abs(panY) <= LIMIT && MathF.Abs(zoom) <= LIMIT;

    internal void Write(Span<byte> bytes)
    {
        BinaryPrimitives.WriteSingleLittleEndian(bytes, panX);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[sizeof(float)..], panY);
        BinaryPrimitives.WriteSingleLittleEndian(bytes[(2 * sizeof(float))..], zoom);
    }

    internal static ScriptExecutionSceneNavigation Read(ReadOnlySpan<byte> bytes)
        => new(
            BinaryPrimitives.ReadSingleLittleEndian(bytes),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[sizeof(float)..]),
            BinaryPrimitives.ReadSingleLittleEndian(bytes[(2 * sizeof(float))..])
        );
}
