using System.Runtime.CompilerServices;

namespace Inno.Core.Mathematics;

/// <summary>
/// Creates integer rectangles from minimum and maximum corners.
/// </summary>
public readonly struct RectIntFactory
{
    /// <summary>
    /// Creates a rectangle from minimum and maximum boundaries; point containment excludes the maximum boundary.
    /// </summary>
    /// <param name="min">
    /// The min consumed by from min max; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="max">
    /// The max consumed by from min max; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated rect int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RectInt FromMinMax(
        Vector2Int min,
        Vector2Int max
    ) => new RectInt(min.x, min.y, max.x - min.x, max.y - min.y);
}
