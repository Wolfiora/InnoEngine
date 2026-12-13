using System;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;

using NumericsQuaternion = System.Numerics.Quaternion;

namespace Inno.Core.Mathematics;

/// <summary>
/// Represents a rotation as a normalized four-component quaternion.
/// </summary>
[DataContract]
public struct Quaternion : IEquatable<Quaternion>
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
    /// The homogeneous or fourth component.
    /// </summary>
    [DataMember]
    public float w;

    /// <summary>
    /// Creates a validated quaternion instance.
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
    public Quaternion(
        float x,
        float y,
        float z,
        float w
    ) {
        this.x = x;
        this.y = y;
        this.z = z;
        this.w = w;
    }

    /// <summary>
    /// Gets a unit-length copy, or the zero value when normalization is undefined.
    /// </summary>
    public Quaternion normalized => Normalize();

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
        return simd.Dot4(x, y, z, w, x, y, z, w);
    }

    /// <summary>
    /// Converts this quaternion to a rotation matrix.
    /// </summary>
    /// <returns>
    /// The validated matrix that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Matrix ToMatrix()
    {
        var matrices = new MatrixFactory();
        return matrices.CreateFromQuaternion(this);
    }

    /// <summary>
    /// Converts this value to its euler angles xyz representation.
    /// </summary>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    public Vector3 ToEulerAnglesXYZ()
    {
        Quaternion normalized = this.normalized;
        float sinY = Math.Clamp(2f * (normalized.x * normalized.z + normalized.w * normalized.y), -1f, 1f);
        float angleY = MathF.Asin(sinY);
        float angleX = MathF.Atan2(
            2f * (normalized.w * normalized.x - normalized.y * normalized.z),
            1f - 2f * (normalized.x * normalized.x + normalized.y * normalized.y)
        );
        float angleZ = MathF.Atan2(
            2f * (normalized.w * normalized.z - normalized.x * normalized.y),
            1f - 2f * (normalized.y * normalized.y + normalized.z * normalized.z)
        );
        return new Vector3(angleX, angleY, angleZ);
    }

    /// <summary>
    /// Converts this value to its euler angles xyzdegrees representation.
    /// </summary>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    public Vector3 ToEulerAnglesXYZDegrees() => ToEulerAnglesXYZ() * (180f / MathF.PI);

    /// <summary>
    /// Converts this value to its euler angles zyx representation.
    /// </summary>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    public Vector3 ToEulerAnglesZYX()
    {
        float sinrCosp = 2 * (w * z + x * y);
        float cosrCosp = 1 - 2 * (y * y + z * z);
        float angleZ = MathF.Atan2(sinrCosp, cosrCosp);

        float sinp = 2 * (w * y - z * x);
        float angleY = MathF.Abs(sinp) >= 1
                       ? MathF.CopySign(MathF.PI / 2, sinp)
                       : MathF.Asin(sinp);

        float sinyCosp = 2 * (w * x + y * z);
        float cosyCosp = 1 - 2 * (x * x + y * y);
        float angleX = MathF.Atan2(sinyCosp, cosyCosp);

        return new Vector3(angleX, angleY, angleZ);
    }

    /// <summary>
    /// Converts this value to its euler angles zyxdegrees representation.
    /// </summary>
    /// <returns>
    /// The validated vector3 that represents the completed operation.
    /// </returns>
    public Vector3 ToEulerAnglesZYXDegrees()
    {
        float sinrCosp = 2 * (w * z + x * y);
        float cosrCosp = 1 - 2 * (y * y + z * z);
        float angleZ = MathF.Atan2(sinrCosp, cosrCosp);

        float sinp = 2 * (w * y - z * x);
        float angleY = MathF.Abs(sinp) >= 1
                       ? MathF.CopySign(MathF.PI / 2, sinp)
                       : MathF.Asin(sinp);

        float sinyCosp = 2 * (w * x + y * z);
        float cosyCosp = 1 - 2 * (x * x + y * y);
        float angleX = MathF.Atan2(sinyCosp, cosyCosp);

        return new Vector3(angleX * 180f / MathF.PI, angleY * 180f / MathF.PI, angleZ * 180f / MathF.PI);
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
    public override bool Equals(object? obj) => obj is Quaternion q && this == q;

    /// <summary>
    /// Determines whether this value and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="other">
    /// The strongly typed value compared with this value.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the requested condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Equals(Quaternion other) => this == other;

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
    public override string ToString() => $"({x:F3}, {y:F3}, {z:F3}, {w:F3})";

    /// <summary>
    /// Returns a unit-length value while handling degenerate input according to the method contract.
    /// </summary>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion Normalize()
    {
        float len = Length();
        if (len < 1e-6f)
        {
            return new Quaternion(0, 0, 0, 1);
        }
        return new Quaternion(x / len, y / len, z / len, w / len);
    }

    /// <summary>
    /// Returns the quaternion conjugate by negating its vector components.
    /// </summary>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion Conjugate() => new Quaternion(-x, -y, -z, w);

    /// <summary>
    /// Calculates the inverse rotation represented by the supplied quaternion.
    /// </summary>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion Inverse()
    {
        float lenSq = LengthSquared();
        if (lenSq < 1e-6f)
        {
            return new Quaternion(0, 0, 0, 1);
        }
        Quaternion conj = Conjugate();
        return new Quaternion(conj.x / lenSq, conj.y / lenSq, conj.z / lenSq, conj.w / lenSq);
    }

    /// <summary>
    /// Interpolates along the shortest spherical path between two rotations.
    /// </summary>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <param name="t">
    /// The interpolation factor, where zero selects the first endpoint and one selects the second.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    public Quaternion Slerp(
        Quaternion b,
        float t
    ) {
        float dot = x * b.x + y * b.y + z * b.z + w * b.w;

        if (dot < 0f)
        {
            b = new Quaternion(-b.x, -b.y, -b.z, -b.w);
            dot = -dot;
        }

        if (dot > 0.9995f)
        {
            // Linear interpolation fallback
            var result = new Quaternion(x + t * (b.x - x), y + t * (b.y - y), z + t * (b.z - z), w + t * (b.w - w));
            return result.Normalize();
        }

        float theta0 = MathF.Acos(dot);
        float sinTheta0 = MathF.Sin(theta0);
        float theta = theta0 * t;
        float sinTheta = MathF.Sin(theta);

        float s0 = MathF.Cos(theta) - dot * sinTheta / sinTheta0;
        float s1 = sinTheta / sinTheta0;

        return new Quaternion(x * s0 + b.x * s1, y * s0 + b.y * s1, z * s0 + b.z * s1, w * s0 + b.w * s1);
    }

    /// <summary>
    /// Multiplies the supplied values according to their algebraic contract.
    /// </summary>
    /// <param name="a">
    /// The first operand or interpolation endpoint.
    /// </param>
    /// <param name="b">
    /// The second operand or interpolation endpoint.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    public static Quaternion operator *(
        Quaternion a,
        Quaternion b
    ) => new Quaternion(
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z
    );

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
    public static bool operator ==(
        Quaternion a,
        Quaternion b
    ) {
        var scalars = new MathHelper();
        return scalars.AlmostEquals(a.x, b.x)
               && scalars.AlmostEquals(a.y, b.y)
               && scalars.AlmostEquals(a.z, b.z)
               && scalars.AlmostEquals(a.w, b.w);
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
    public static bool operator !=(
        Quaternion a,
        Quaternion b
    ) => !(a == b);

    /// <summary>
    /// Converts the supplied value to <see cref="System.Numerics.Quaternion"/>.
    /// </summary>
    /// <param name="q">
    /// The q consumed by convert; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated system.numerics.quaternion that represents the completed operation.
    /// </returns>
    public static implicit operator NumericsQuaternion(Quaternion q) => new(q.x, q.y, q.z, q.w);

    /// <summary>
    /// Converts the supplied value to <see cref="Quaternion"/>.
    /// </summary>
    /// <param name="q">
    /// The q consumed by convert; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    public static implicit operator Quaternion(NumericsQuaternion q) => new(q.X, q.Y, q.Z, q.W);
}
