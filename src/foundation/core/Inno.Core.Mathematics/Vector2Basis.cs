namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector2 coordinates.
/// </summary>
public readonly struct Vector2Basis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>
    public Vector2 zero => new(0f, 0f);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector2 one => new(1f, 1f);

    /// <summary>
    /// A unit value aligned with the x axis.
    /// </summary>
    public Vector2 unitX => new(1f, 0f);

    /// <summary>
    /// A unit value aligned with the y axis.
    /// </summary>
    public Vector2 unitY => new(0f, 1f);
}
