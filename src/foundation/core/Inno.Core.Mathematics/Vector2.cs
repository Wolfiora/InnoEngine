using System;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

using NumericsVector2 = System.Numerics.Vector2;

namespace Inno.Core.Mathematics;

/// <summary>
/// Represents a mutable vector2 value with component-wise arithmetic semantics.
/// </summary>
[DataContract]
public struct Vector2 : IEquatable<Vector2>
{
    /// <summary>
    /// The horizontal or first component.
    /// </summary>
    [DataMember]
    public float x;

    /// <summary>
    /// The vertical or second component.
    /// </summary>
    [DataMember]
    public float y;

    /// <summary>
    /// Creates a vector from explicit component values.
    /// </summary>
    /// <param name="x">
    /// The horizontal or first component.
    /// </param>
    /// <param name="y">
    /// The vertical or second component.
    /// </param>
    public Vector2(
        float x,
        float y
    ) {
        this.x = x;
        this.y = y;
    }

    /// <summary>
    /// Gets a unit-length copy, or the zero value when normalization is undefined.
    /// </summary>
    public Vector2 normalized
    {
        get
        {
            float len = Length();
            return len > 0f ? this / len : default(Vector2);
        }
    }

    /// <summary>
    /// Calculates the Euclidean magnitude of this value.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Length() => MathF.Sqrt(LengthSquared());

    /// <summary>
    /// Calculates the squared Euclidean magnitude without a square-root operation.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float LengthSquared()
    {
        var simd = new SimdMath();
        return simd.Dot2(x, y, x, y);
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
    public override bool Equals(object? obj) => obj is Vector2 other && Equals(other);

    /// <summary>
    /// Determines whether this value and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="other">
    /// The strongly typed value compared with this value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Equals(Vector2 other)
    {
        var scalars = new MathHelper();
        return scalars.AlmostEquals(x, other.x) && scalars.AlmostEquals(y, other.y);
    }

    /// <summary>
    /// Computes a hash code consistent with the implemented equality contract.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    public override int GetHashCode() => HashCode.Combine(x, y);

    /// <summary>
    /// Formats this value as a human-readable component list.
    /// </summary>
    /// <returns>
    /// The validated text representation owned by the caller.
    /// </returns>
    public override string ToString() => $"({x:F2}, {y:F2})";

    /// <summary>
    /// Returns a unit-length value while handling degenerate input according to the method contract.
    /// </summary>
    /// <param name="epsilon">
    /// The positive tolerance below which input is treated as degenerate.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 NormalizeSafe(float epsilon = MathHelper.TOLERANCE)
    {
        float len = Length();
        return len > epsilon ? this / len : default(Vector2);
    }

    /// <summary>
    /// Calculates the scalar dot product of two values.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Dot(Vector2 b)
    {
        var simd = new SimdMath();
        return simd.Dot2(x, y, b.x, b.y);
    }

    /// <summary>
    /// Calculates the unsigned angle in radians between two values.
    /// </summary>
    /// <param name="to">
    /// The destination value used by the operation.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Angle(Vector2 to)
    {
        float denom = Length() * to.Length();
        if (denom <= MathHelper.TOLERANCE)
        {
            return 0f;
        }

        float cos = Dot(to) / denom;
        cos = Math.Clamp(cos, -1f, 1f);
        return MathF.Acos(cos);
    }

    /// <summary>
    /// Calculates the signed angle in radians from one value to another.
    /// </summary>
    /// <param name="to">
    /// The destination value used by the operation.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float SignedAngle(Vector2 to)
    {
        float unsigned = Angle(to);
        float sign = MathF.Sign(x * to.y - y * to.x);
        return unsigned * sign;
    }

    /// <summary>
    /// Projects the supplied value onto the requested dimensional space.
    /// </summary>
    /// <param name="onto">
    /// The onto consumed by project; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Project(Vector2 onto)
    {
        float denom = onto.Dot(onto);
        if (denom <= MathHelper.TOLERANCE)
        {
            return default(Vector2);
        }

        return onto * (Dot(onto) / denom);
    }

    /// <summary>
    /// Interpolates linearly between two values without clamping the interpolation factor.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <param name="t">
    /// The interpolation factor, where zero selects the first endpoint and one selects the second.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Lerp(
        Vector2 b,
        float t
    ) => new Vector2(x + (b.x - x) * t, y + (b.y - y) * t);

    /// <summary>
    /// Selects the minimum value independently for each component.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Min(Vector2 b) => new Vector2(MathF.Min(x, b.x), MathF.Min(y, b.y));

    /// <summary>
    /// Selects the maximum value independently for each component.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Max(Vector2 b) => new Vector2(MathF.Max(x, b.x), MathF.Max(y, b.y));

    /// <summary>
    /// Reflects an incident value across the supplied normal.
    /// </summary>
    /// <param name="n">
    /// The surface normal used by the operation.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Reflect(Vector2 n) => this - 2f * Dot(n) * n;

    /// <summary>
    /// Transforms the supplied value by the requested transformation.
    /// </summary>
    /// <param name="m">
    /// The transformation matrix applied to the supplied value.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Transform(Matrix m)
    {
        float x = m.m11 * this.x + m.m12 * this.y + m.m14;
        float y = m.m21 * this.x + m.m22 * this.y + m.m24;
        return new Vector2(x, y);
    }

    /// <summary>
    /// Transforms the supplied value by the requested transformation.
    /// </summary>
    /// <param name="rotation">
    /// The rotation applied to the supplied value.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 Transform(Quaternion rotation)
    {
        float x = rotation.x;
        float y = rotation.y;
        float z = rotation.z;
        float w = rotation.w;
        return new Vector2(
            this.x * (1f - 2f * (y * y + z * z))
            + this.y * (2f * (x * y - z * w)),
            this.x * (2f * (x * y + z * w))
            + this.y * (1f - 2f * (x * x + z * z))
        );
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
    /// The validated vector2 that represents the completed operation.
    /// </returns>

    // Operators
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator +(
        Vector2 a,
        Vector2 b
    ) => new Vector2(a.x + b.x, a.y + b.y);

    /// <summary>
    /// Subtracts or negates the supplied value component by component.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator -(Vector2 v) => new Vector2(-v.x, -v.y);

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
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator -(
        Vector2 a,
        Vector2 b
    ) => new Vector2(a.x - b.x, a.y - b.y);

    /// <summary>
    /// Multiplies the supplied values according to their algebraic contract.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <param name="scalar">
    /// The scalar applied to every component.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator *(
        Vector2 v,
        float scalar
    ) => new Vector2(v.x * scalar, v.y * scalar);

    /// <summary>
    /// Multiplies the supplied values according to their algebraic contract.
    /// </summary>
    /// <param name="scalar">
    /// The scalar applied to every component.
    /// </param>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator *(
        float scalar,
        Vector2 v
    ) => v * scalar;

    /// <summary>
    /// Divides the supplied value by the scalar divisor component by component.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <param name="scalar">
    /// The scalar applied to every component.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 operator /(
        Vector2 v,
        float scalar
    ) => new Vector2(v.x / scalar, v.y / scalar);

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
        Vector2 a,
        Vector2 b
    ) {
        var scalars = new MathHelper();
        return scalars.AlmostEquals(a.x, b.x) && scalars.AlmostEquals(a.y, b.y);
    }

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
        Vector2 a,
        Vector2 b
    ) => !(a == b);

    /// <summary>
    /// Converts the supplied value to <see cref="System.Numerics.Vector2"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated system.numerics.vector2 that represents the completed operation.
    /// </returns>
    public static implicit operator NumericsVector2(Vector2 v) => new(v.x, v.y);

    /// <summary>
    /// Converts the supplied value to <see cref="Vector2"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector2 that represents the completed operation.
    /// </returns>
    public static implicit operator Vector2(NumericsVector2 v) => new(v.X, v.Y);
}
