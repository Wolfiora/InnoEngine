namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector3 coordinates.
/// </summary>
public readonly struct Vector3Basis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>
    public Vector3 zero => new(0, 0, 0);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector3 one => new(1, 1, 1);

    /// <summary>
    /// Gets the unit vector pointing along the positive Y axis.
    /// </summary>
    public Vector3 up => new(0, 1, 0);

    /// <summary>
    /// Gets the unit vector pointing along the negative Y axis.
    /// </summary>
    public Vector3 down => new(0, -1, 0);

    /// <summary>
    /// Gets the unit vector pointing along the negative X axis.
    /// </summary>
    public Vector3 left => new(-1, 0, 0);

    /// <summary>
    /// Gets the unit vector pointing along the positive X axis.
    /// </summary>
    public Vector3 right => new(1, 0, 0);

    /// <summary>
    /// Gets the unit vector pointing along the positive Z axis.
    /// </summary>
    public Vector3 forward => new(0, 0, 1);

    /// <summary>
    /// Gets the unit vector pointing along the negative Z axis.
    /// </summary>
    public Vector3 back => new(0, 0, -1);
}
