namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector2Int coordinates.
/// </summary>
public readonly struct Vector2IntBasis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>

    // Common constants
    public Vector2Int zero => new(0, 0);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector2Int one => new(1, 1);

    /// <summary>
    /// A unit value aligned with the x axis.
    /// </summary>
    public Vector2Int unitX => new(1, 0);

    /// <summary>
    /// A unit value aligned with the y axis.
    /// </summary>
    public Vector2Int unitY => new(0, 1);
}
