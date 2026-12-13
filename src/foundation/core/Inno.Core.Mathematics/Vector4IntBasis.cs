namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector4Int coordinates.
/// </summary>
public readonly struct Vector4IntBasis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>
    public Vector4Int zero => new(0, 0, 0, 0);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector4Int one => new(1, 1, 1, 1);

    /// <summary>
    /// A unit value aligned with the x axis.
    /// </summary>
    public Vector4Int unitX => new(1, 0, 0, 0);

    /// <summary>
    /// A unit value aligned with the y axis.
    /// </summary>
    public Vector4Int unitY => new(0, 1, 0, 0);

    /// <summary>
    /// A unit value aligned with the z axis.
    /// </summary>
    public Vector4Int unitZ => new(0, 0, 1, 0);

    /// <summary>
    /// A unit value aligned with the w axis.
    /// </summary>
    public Vector4Int unitW => new(0, 0, 0, 1);
}
