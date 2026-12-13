namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector4 coordinates.
/// </summary>
public readonly struct Vector4Basis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>
    public Vector4 zero => new(0, 0, 0, 0);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector4 one => new(1, 1, 1, 1);

    /// <summary>
    /// A unit value aligned with the x axis.
    /// </summary>
    public Vector4 unitX => new(1, 0, 0, 0);

    /// <summary>
    /// A unit value aligned with the y axis.
    /// </summary>
    public Vector4 unitY => new(0, 1, 0, 0);

    /// <summary>
    /// A unit value aligned with the z axis.
    /// </summary>
    public Vector4 unitZ => new(0, 0, 1, 0);

    /// <summary>
    /// A unit value aligned with the w axis.
    /// </summary>
    public Vector4 unitW => new(0, 0, 0, 1);
}
