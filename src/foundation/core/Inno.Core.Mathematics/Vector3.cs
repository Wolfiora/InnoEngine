using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Serialization;

using NumericsVector3 = System.Numerics.Vector3;

namespace Inno.Core.Mathematics;

/// <summary>
/// Represents a mutable vector3 value with component-wise arithmetic semantics.
/// </summary>
[DataContract]
public struct Vector3 : IEquatable<Vector3>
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
    /// The depth or third component.
    /// </summary>
    [DataMember]
    public float z;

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
    public Vector3(
        float x,
        float y,
        float z
    ) {
        this.x = x;
        this.y = y;
        this.z = z;
    }

    /// <summary>
    /// Gets a unit-length copy, or the zero value when normalization is undefined.
    /// </summary>
    public Vector3 normalized
    {
        get
        {
            float len = Length();
            return len > 0 ? this / len : default(Vector3);
        }
    }

    /// <summary>
    /// Calculates the Euclidean magnitude of this value.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>

    // Lengths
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
        return simd.Dot3(x, y, z, x, y, z);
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
    public override bool Equals(object? obj) => obj is Vector3 other && this == other;

    /// <summary>
    /// Determines whether this value and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="other">
    /// The strongly typed value compared with this value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Equals(Vector3 other) => this == other;

    /// <summary>
    /// Computes a hash code consistent with the implemented equality contract.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    public override int GetHashCode() => HashCode.Combine(x, y, z);

    /// <summary>
    /// Formats this value as a human-readable component list.
    /// </summary>
    /// <returns>
    /// The validated text representation owned by the caller.
    /// </returns>
    public override string ToString() => $"({x}, {y}, {z})";

    /// <summary>
    /// Returns a unit-length value while handling degenerate input according to the method contract.
    /// </summary>
    /// <param name="epsilon">
    /// The positive tolerance below which input is treated as degenerate.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 NormalizeSafe(float epsilon = MathHelper.TOLERANCE)
    {
        float len = Length();
        return len > epsilon ? this / len : default(Vector3);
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

    // Dot product
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Dot(Vector3 b)
    {
        var simd = new SimdMath();
        return simd.Dot3(x, y, z, b.x, b.y, b.z);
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
    public float Angle(Vector3 to)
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
    /// <param name="axis">
    /// The axis consumed by signed angle; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float SignedAngle(
        Vector3 to,
        Vector3 axis
    ) {
        float unsigned = Angle(to);
        Vector3 cross = Cross(to);
        float sign = MathF.Sign(axis.Dot(cross));
        return unsigned * sign;
    }

    /// <summary>
    /// Projects the supplied value onto the requested dimensional space.
    /// </summary>
    /// <param name="onto">
    /// The onto consumed by project; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Project(Vector3 onto)
    {
        float denom = onto.Dot(onto);
        if (denom <= MathHelper.TOLERANCE)
        {
            return default(Vector3);
        }

        return onto * (Dot(onto) / denom);
    }

    /// <summary>
    /// Calculates the vector perpendicular to both supplied vectors.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>

    // Cross product
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Cross(Vector3 b) => new(y * b.z - z * b.y, z * b.x - x * b.z, x * b.y - y * b.x);

    /// <summary>
    /// Calculates the Euclidean distance between two points.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>

    // Distance
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Distance(Vector3 b) => (this - b).Length();

    /// <summary>
    /// Interpolates linearly after clamping the interpolation factor to [0, 1].
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <param name="t">
    /// The interpolation factor, where zero selects the first endpoint and one selects the second.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>

    // Lerp
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Lerp(
        Vector3 b,
        float t
    ) => this + (b - this) * Math.Clamp(t, 0f, 1f);

    /// <summary>
    /// Reflects an incident value across the supplied normal.
    /// </summary>
    /// <param name="normal">
    /// The surface normal used by the operation.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>

    // Reflect
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Reflect(Vector3 normal) => this - 2f * Dot(normal) * normal;

    /// <summary>
    /// Transforms a position as a column vector with an implicit homogeneous coordinate of one.
    /// </summary>
    /// <param name="matrix">
    /// The transformation matrix applied to the supplied value.
    /// </param>
    /// <returns>
    /// The transformed XYZ components, including translation. No perspective divide is performed.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Transform(Matrix matrix)
    {
        var simd = new SimdMath();
        if (Sse.IsSupported || AdvSimd.IsSupported)
        {
            Vector128<float> v = Vector128.Create(this.x, this.y, this.z, 1f);
            Vector128<float> row1 = Vector128.Create(matrix.m11, matrix.m12, matrix.m13, matrix.m14);
            Vector128<float> row2 = Vector128.Create(matrix.m21, matrix.m22, matrix.m23, matrix.m24);
            Vector128<float> row3 = Vector128.Create(matrix.m31, matrix.m32, matrix.m33, matrix.m34);

            float x = simd.Dot4(row1, v);
            float y = simd.Dot4(row2, v);
            float z = simd.Dot4(row3, v);
            return new Vector3(x, y, z);
        }

        float tx = matrix.m11 * this.x + matrix.m12 * this.y + matrix.m13 * this.z + matrix.m14;
        float ty = matrix.m21 * this.x + matrix.m22 * this.y + matrix.m23 * this.z + matrix.m24;
        float tz = matrix.m31 * this.x + matrix.m32 * this.y + matrix.m33 * this.z + matrix.m34;
        return new Vector3(tx, ty, tz);
    }

    /// <summary>
    /// Transforms the supplied value by the requested transformation.
    /// </summary>
    /// <param name="rotation">
    /// The rotation applied to the supplied value.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 Transform(Quaternion rotation)
    {
        float x = this.x;
        float y = this.y;
        float z = this.z;
        float qx = rotation.x;
        float qy = rotation.y;
        float qz = rotation.z;
        float qw = rotation.w;

        float num1 = 2f * (qy * z - qz * y);
        float num2 = 2f * (qz * x - qx * z);
        float num3 = 2f * (qx * y - qy * x);

        float rx = x + num1 * qw + (qy * num3 - qz * num2);
        float ry = y + num2 * qw + (qz * num1 - qx * num3);
        float rz = z + num3 * qw + (qx * num2 - qy * num1);

        return new Vector3(rx, ry, rz);
    }

    /// <summary>
    /// Applies the matrix's upper-left 3-by-3 linear transform without translation.
    /// </summary>
    /// <param name="matrix">
    /// The transformation matrix applied to the supplied value.
    /// </param>
    /// <returns>
    /// The transformed components without normalization or an automatically computed inverse transpose.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector3 TransformNormal(Matrix matrix)
    {
        var simd = new SimdMath();
        if (Sse.IsSupported || AdvSimd.IsSupported)
        {
            Vector128<float> v = Vector128.Create(this.x, this.y, this.z, 0f);
            Vector128<float> row1 = Vector128.Create(matrix.m11, matrix.m12, matrix.m13, 0f);
            Vector128<float> row2 = Vector128.Create(matrix.m21, matrix.m22, matrix.m23, 0f);
            Vector128<float> row3 = Vector128.Create(matrix.m31, matrix.m32, matrix.m33, 0f);

            float x = simd.Dot4(row1, v);
            float y = simd.Dot4(row2, v);
            float z = simd.Dot4(row3, v);
            return new Vector3(x, y, z);
        }

        float tx = matrix.m11 * this.x + matrix.m12 * this.y + matrix.m13 * this.z;
        float ty = matrix.m21 * this.x + matrix.m22 * this.y + matrix.m23 * this.z;
        float tz = matrix.m31 * this.x + matrix.m32 * this.y + matrix.m33 * this.z;
        return new Vector3(tx, ty, tz);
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
    /// The validated vector3 that represents the completed operation.
    /// </returns>

    // Operators
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator +(
        Vector3 a,
        Vector3 b
    ) => new(a.x + b.x, a.y + b.y, a.z + b.z);

    /// <summary>
    /// Subtracts or negates the supplied value component by component.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator -(Vector3 v) => new(-v.x, -v.y, -v.z);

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
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator -(
        Vector3 a,
        Vector3 b
    ) => new(a.x - b.x, a.y - b.y, a.z - b.z);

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
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator *(
        Vector3 v,
        float s
    ) => new(v.x * s, v.y * s, v.z * s);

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
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator *(
        float s,
        Vector3 v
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
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector3 operator /(
        Vector3 v,
        float s
    ) => new(v.x / s, v.y / s, v.z / s);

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
        Vector3 a,
        Vector3 b
    ) {
        var scalars = new MathHelper();
        return scalars.AlmostEquals(a.x, b.x)
               && scalars.AlmostEquals(a.y, b.y)
               && scalars.AlmostEquals(a.z, b.z);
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
        Vector3 a,
        Vector3 b
    ) => !(a == b);

    /// <summary>
    /// Converts the supplied value to <see cref="System.Numerics.Vector3"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated system.numerics.vector3 that represents the completed operation.
    /// </returns>
    public static implicit operator NumericsVector3(Vector3 v) => new(v.x, v.y, v.z);

    /// <summary>
    /// Converts the supplied value to <see cref="Vector3"/>.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    public static implicit operator Vector3(NumericsVector3 v) => new(v.X, v.Y, v.Z);
}
