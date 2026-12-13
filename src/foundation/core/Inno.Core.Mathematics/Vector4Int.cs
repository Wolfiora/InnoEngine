using System;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

namespace Inno.Core.Mathematics;

/// <summary>
/// Represents a mutable vector4int value with component-wise arithmetic semantics.
/// </summary>
[DataContract]
public struct Vector4Int : IEquatable<Vector4Int>
{
    /// <summary>
    /// The horizontal or first component.
    /// </summary>
    [DataMember]
    public int x;

    /// <summary>
    /// The vertical or second component.
    /// </summary>
    [DataMember]
    public int y;

    /// <summary>
    /// The depth or third component.
    /// </summary>
    [DataMember]
    public int z;

    /// <summary>
    /// The homogeneous or fourth component.
    /// </summary>
    [DataMember]
    public int w;

    /// <summary>
    /// Creates a vector from explicit component values.
    /// </summary>
    /// <param name="x">
    /// The horizontal or first component.
    /// </param>
    /// <param name="y">
    /// The vertical or second component.
    /// </param>
    /// <param name="z">
    /// The depth or third component.
    /// </param>
    /// <param name="w">
    /// The homogeneous or fourth component.
    /// </param>
    public Vector4Int(
        int x,
        int y,
        int z,
        int w
    ) {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    /// <summary>
    /// Determines whether this value and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="obj">
    /// The object compared with this value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public override bool Equals(object? obj) => obj is Vector4Int other && Equals(other);

    /// <summary>
    /// Determines whether this value and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="other">
    /// The strongly typed value compared with this value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Equals(Vector4Int other) => this == other;

    /// <summary>
    /// Computes a hash code consistent with the implemented equality contract.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    public override int GetHashCode() => HashCode.Combine(x, y, z, w);

    /// <summary>
    /// Formats this value as a human-readable component list.
    /// </summary>
    /// <returns>
    /// The validated text representation owned by the caller.
    /// </returns>
    public override string ToString() => $"({x}, {y}, {z}, {w})";

    /// <summary>
    /// Calculates the scalar dot product of two values.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>

    // Dot product
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Dot(Vector4Int b) => x * b.x + y * b.y + z * b.z + w * b.w;

    /// <summary>
    /// Clamps the interpolation factor to [0, 1] and truncates each interpolated component to an integer.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <param name="t">
    /// The interpolation factor, where zero selects the first endpoint and one selects the second.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>

    // Lerp (integer lerp)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4Int Lerp(
        Vector4Int b,
        float t
    ) {
        t = Math.Clamp(t, 0f, 1f);
        return new Vector4Int(
            (int)(x + (b.x - x) * t),
            (int)(y + (b.y - y) * t),
            (int)(z + (b.z - z) * t),
            (int)(w + (b.w - w) * t)
        );
    }

    /// <summary>
    /// Reflects an incident value across the supplied normal.
    /// </summary>
    /// <param name="normal">
    /// The surface normal used by the operation.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>

    // Reflect
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4Int Reflect(Vector4Int normal)
    {
        int dot = Dot(normal);
        return this - 2 * dot * normal;
    }

    /// <summary>
    /// Transforms the supplied value by the requested transformation.
    /// </summary>
    /// <param name="m">
    /// The transformation matrix applied to the supplied value.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>

    // Transform by Matrix (column vector)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector4Int Transform(Matrix m)
    {
        int tx = (int)(m.m11 * x + m.m12 * y + m.m13 * z + m.m14 * w);
        int ty = (int)(m.m21 * x + m.m22 * y + m.m23 * z + m.m24 * w);
        int tz = (int)(m.m31 * x + m.m32 * y + m.m33 * z + m.m34 * w);
        int tw = (int)(m.m41 * x + m.m42 * y + m.m43 * z + m.m44 * w);
        return new Vector4Int(tx, ty, tz, tw);
    }

    /// <summary>
    /// Adds the supplied values component by component.
    /// </summary>
    /// <param name="a">
    /// The first operand or interpolation endpoint.
    /// </param>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>

    // Operators
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator +(
        Vector4Int a,
        Vector4Int b
    ) => new(a.x + b.x, a.y + b.y, a.z + b.z, a.w + b.w);

    /// <summary>
    /// Subtracts or negates the supplied value component by component.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator -(Vector4Int v) => new(-v.x, -v.y, -v.z, -v.w);

    /// <summary>
    /// Subtracts or negates the supplied value component by component.
    /// </summary>
    /// <param name="a">
    /// The first operand or interpolation endpoint.
    /// </param>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator -(
        Vector4Int a,
        Vector4Int b
    ) => new(a.x - b.x, a.y - b.y, a.z - b.z, a.w - b.w);

    /// <summary>
    /// Multiplies the supplied values according to their algebraic contract.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <param name="s">
    /// The s consumed by *; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator *(
        Vector4Int v,
        int s
    ) => new(v.x * s, v.y * s, v.z * s, v.w * s);

    /// <summary>
    /// Multiplies the supplied values according to their algebraic contract.
    /// </summary>
    /// <param name="s">
    /// The s consumed by *; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator *(
        int s,
        Vector4Int v
    ) => v * s;

    /// <summary>
    /// Divides the supplied value by the scalar divisor component by component.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <param name="s">
    /// The s consumed by /; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector4Int operator /(
        Vector4Int v,
        int s
    ) => new(v.x / s, v.y / s, v.z / s, v.w / s);

    /// <summary>
    /// Determines whether the supplied values are equal under the type's equality tolerance.
    /// </summary>
    /// <param name="a">
    /// The first operand or interpolation endpoint.
    /// </param>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(
        Vector4Int a,
        Vector4Int b
    ) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

    /// <summary>
    /// Determines whether the supplied values differ under the type's equality tolerance.
    /// </summary>
    /// <param name="a">
    /// The first operand or interpolation endpoint.
    /// </param>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(
        Vector4Int a,
        Vector4Int b
    ) => !(a == b);

    /// <summary>
    /// Converts the supplied value to <see cref="Vector4"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector4 that represents the completed operation.
    /// </returns>

    // Conversions
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Vector4(Vector4Int v) => new(v.x, v.y, v.z, v.w);

    /// <summary>
    /// Converts the supplied value to <see cref="Vector4Int"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector4int that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static explicit operator Vector4Int(Vector4 v) => new((int)v.x, (int)v.y, (int)v.z, (int)v.w);
}
