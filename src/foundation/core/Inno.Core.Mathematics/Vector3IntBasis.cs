namespace Inno.Core.Mathematics;

/// <summary>
/// Provides zero, unit and axis values for Vector3Int coordinates.
/// </summary>
public readonly struct Vector3IntBasis
{
    /// <summary>
    /// A value whose components are all zero.
    /// </summary>
    public Vector3Int zero => new(0, 0, 0);

    /// <summary>
    /// A value whose components are all one.
    /// </summary>
    public Vector3Int one => new(1, 1, 1);

    /// <summary>
    /// Gets the unit vector pointing along the positive Y axis.
    /// </summary>
    public Vector3Int up => new(0, 1, 0);

    /// <summary>
    /// Gets the unit vector pointing along the negative Y axis.
    /// </summary>
    public Vector3Int down => new(0, -1, 0);

    /// <summary>
    /// Gets the unit vector pointing along the negative X axis.
    /// </summary>
    public Vector3Int left => new(-1, 0, 0);

    /// <summary>
    /// Gets the unit vector pointing along the positive X axis.
    /// </summary>
    public Vector3Int right => new(1, 0, 0);

    /// <summary>
    /// Gets the unit vector pointing along the positive Z axis.
    /// </summary>
    public Vector3Int forward => new(0, 0, 1);

    /// <summary>
    /// Gets the unit vector pointing along the negative Z axis.
    /// </summary>
    public Vector3Int back => new(0, 0, -1);
}
