using System;
using System.Runtime.CompilerServices;

namespace Inno.Core.Mathematics;

/// <summary>
/// Constructs rotations from axes, Euler angles and transformation matrices.
/// </summary>
public readonly struct RotationFactory
{
    /// <summary>
    /// Gets the identity transformation.
    /// </summary>
    public Quaternion identity => new Quaternion(0, 0, 0, 1);

    /// <summary>
    /// Creates and validates a caller-owned from axis angle value.
    /// </summary>
    /// <param name="axis">
    /// The axis consumed by create from axis angle; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="angle">
    /// The angle consumed by create from axis angle; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion CreateFromAxisAngle(
        Vector3 axis,
        float angle
    ) {
        axis = axis.normalized;
        float halfAngle = angle * 0.5f;
        float sin = MathF.Sin(halfAngle);
        return new Quaternion(axis.x * sin, axis.y * sin, axis.z * sin, MathF.Cos(halfAngle));
    }

    /// <summary>
    /// Creates a quaternion from a rotation matrix.
    /// </summary>
    /// <param name="m">
    /// The transformation matrix applied to the supplied value.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion FromRotationMatrix(Matrix m)
    {
        float trace = m.m11 + m.m22 + m.m33;
        if (trace > 0f)
        {
            float s = MathF.Sqrt(trace + 1f) * 2f;
            float invS = 1f / s;
            return new Quaternion((m.m32 - m.m23) * invS, (m.m13 - m.m31) * invS, (m.m21 - m.m12) * invS, 0.25f * s).Normalize();
        }

        if (m.m11 > m.m22 && m.m11 > m.m33)
        {
            float s = MathF.Sqrt(1f + m.m11 - m.m22 - m.m33) * 2f;
            float invS = 1f / s;
            return new Quaternion(0.25f * s, (m.m12 + m.m21) * invS, (m.m13 + m.m31) * invS, (m.m32 - m.m23) * invS).Normalize();
        }

        if (m.m22 > m.m33)
        {
            float s = MathF.Sqrt(1f + m.m22 - m.m11 - m.m33) * 2f;
            float invS = 1f / s;
            return new Quaternion((m.m12 + m.m21) * invS, 0.25f * s, (m.m23 + m.m32) * invS, (m.m13 - m.m31) * invS).Normalize();
        }

        float sFinal = MathF.Sqrt(1f + m.m33 - m.m11 - m.m22) * 2f;
        float invFinal = 1f / sFinal;
        return new Quaternion(
            (m.m13 + m.m31) * invFinal,
            (m.m23 + m.m32) * invFinal,
            0.25f * sFinal,
            (m.m21 - m.m12) * invFinal
        ).Normalize();
    }

    /// <summary>
    /// Creates a rotation quaternion that looks in <paramref name="forward"/> direction with the given <paramref name="up"/>.
    /// </summary>
    /// <param name="forward">
    /// The forward consumed by look rotation; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="up">
    /// The up consumed by look rotation; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion LookRotation(
        Vector3 forward,
        Vector3 up
    ) {
        Vector3 z = forward.NormalizeSafe();
        Vector3 x = up.Cross(z).NormalizeSafe();
        Vector3 y = z.Cross(x);

        var m = new Matrix(x.x, y.x, z.x, 0f, x.y, y.y, z.y, 0f, x.z, y.z, z.z, 0f, 0f,  0f,  0f,  1f);

        return FromRotationMatrix(m);
    }

    /// <summary>
    /// Creates and validates a caller-owned from yaw pitch roll value.
    /// </summary>
    /// <param name="yaw">
    /// The yaw consumed by create from yaw pitch roll; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="pitch">
    /// The pitch consumed by create from yaw pitch roll; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="roll">
    /// The roll consumed by create from yaw pitch roll; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion CreateFromYawPitchRoll(
        float yaw,
        float pitch,
        float roll
    ) => FromEulerAnglesZYX(new Vector3(pitch, yaw, roll));

    /// <summary>
    /// Creates the target representation from the supplied euler angles xyz value.
    /// </summary>
    /// <param name="euler">
    /// The euler consumed by from euler angles xyz; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion FromEulerAnglesXYZ(Vector3 euler)
    {
        float cx = MathF.Cos(euler.x * 0.5f);
        float sx = MathF.Sin(euler.x * 0.5f);
        float cy = MathF.Cos(euler.y * 0.5f);
        float sy = MathF.Sin(euler.y * 0.5f);
        float cz = MathF.Cos(euler.z * 0.5f);
        float sz = MathF.Sin(euler.z * 0.5f);

        return new Quaternion(
            sx * cy * cz + cx * sy * sz,
            cx * sy * cz - sx * cy * sz,
            cx * cy * sz + sx * sy * cz,
            cx * cy * cz - sx * sy * sz
        );
    }

    /// <summary>
    /// Creates the target representation from the supplied euler angles xyzdegrees value.
    /// </summary>
    /// <param name="eulerDegrees">
    /// The euler degrees consumed by from euler angles xyzdegrees; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion FromEulerAnglesXYZDegrees(Vector3 eulerDegrees)
    {
        Vector3 euler = eulerDegrees * (MathF.PI / 180f);

        float cx = MathF.Cos(euler.x * 0.5f);
        float sx = MathF.Sin(euler.x * 0.5f);
        float cy = MathF.Cos(euler.y * 0.5f);
        float sy = MathF.Sin(euler.y * 0.5f);
        float cz = MathF.Cos(euler.z * 0.5f);
        float sz = MathF.Sin(euler.z * 0.5f);

        return new Quaternion(
            sx * cy * cz + cx * sy * sz,
            cx * sy * cz - sx * cy * sz,
            cx * cy * sz + sx * sy * cz,
            cx * cy * cz - sx * sy * sz
        );
    }

    /// <summary>
    /// Creates the target representation from the supplied euler angles zyx value.
    /// </summary>
    /// <param name="euler">
    /// The euler consumed by from euler angles zyx; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion FromEulerAnglesZYX(Vector3 euler)
    {
        float cz = MathF.Cos(euler.z * 0.5f);
        float sz = MathF.Sin(euler.z * 0.5f);
        float cy = MathF.Cos(euler.y * 0.5f);
        float sy = MathF.Sin(euler.y * 0.5f);
        float cx = MathF.Cos(euler.x * 0.5f);
        float sx = MathF.Sin(euler.x * 0.5f);

        return new Quaternion(
            sx * cy * cz - cx * sy * sz,
            cx * sy * cz + sx * cy * sz,
            cx * cy * sz - sx * sy * cz,
            cx * cy * cz + sx * sy * sz
        );
    }

    /// <summary>
    /// Creates the target representation from the supplied euler angles zyxdegrees value.
    /// </summary>
    /// <param name="eulerDegrees">
    /// The euler degrees consumed by from euler angles zyxdegrees; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated quaternion that represents the completed operation.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Quaternion FromEulerAnglesZYXDegrees(Vector3 eulerDegrees)
    {
        Vector3 euler = eulerDegrees * (MathF.PI / 180f);

        float cz = MathF.Cos(euler.z * 0.5f);
        float sz = MathF.Sin(euler.z * 0.5f);
        float cy = MathF.Cos(euler.y * 0.5f);
        float sy = MathF.Sin(euler.y * 0.5f);
        float cx = MathF.Cos(euler.x * 0.5f);
        float sx = MathF.Sin(euler.x * 0.5f);

        return new Quaternion(
            sx * cy * cz - cx * sy * sz,
            cx * sy * cz + sx * cy * sz,
            cx * cy * sz - sx * sy * cz,
            cx * cy * cz + sx * sy * sz
        );
    }
}
