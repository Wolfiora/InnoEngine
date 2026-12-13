using System;

namespace Inno.Core.Mathematics;

/// <summary>
/// Builds column-vector transformation and projection matrices.
/// </summary>
public readonly struct MatrixFactory
{
    /// <summary>
    /// Gets the identity matrix.
    /// </summary>
    public Matrix identity => new Matrix(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    /// <summary>
    /// Creates a translation matrix.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// A translation matrix.
    /// </returns>
    public Matrix CreateTranslation(Vector3 v) => CreateTranslation(v.x, v.y, v.z);

    /// <summary>
    /// Creates a translation matrix.
    /// </summary>
    /// <param name="x">
    /// Translation on X axis.
    /// </param>
    /// <param name="y">
    /// Translation on Y axis.
    /// </param>
    /// <param name="z">
    /// Translation on Z axis.
    /// </param>
    /// <returns>
    /// A translation matrix whose translation resides in (m14, m24, m34).
    /// </returns>
    public Matrix CreateTranslation(
        float x,
        float y,
        float z
    ) => new Matrix(1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z, 0, 0, 0, 1);

    /// <summary>
    /// Creates a uniform scale matrix.
    /// </summary>
    /// <param name="scale">
    /// The scale consumed by create scale; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// A scale matrix.
    /// </returns>
    public Matrix CreateScale(float scale) => CreateScale(scale, scale, scale);

    /// <summary>
    /// Creates a non-uniform scale matrix.
    /// </summary>
    /// <param name="v">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// A scale matrix.
    /// </returns>
    public Matrix CreateScale(Vector3 v) => CreateScale(v.x, v.y, v.z);

    /// <summary>
    /// Creates a non-uniform scale matrix.
    /// </summary>
    /// <param name="x">
    /// Scale factor on X axis.
    /// </param>
    /// <param name="y">
    /// Scale factor on Y axis.
    /// </param>
    /// <param name="z">
    /// Scale factor on Z axis.
    /// </param>
    /// <returns>
    /// A scale matrix.
    /// </returns>
    public Matrix CreateScale(
        float x,
        float y,
        float z
    ) => new Matrix(x, 0, 0, 0, 0, y, 0, 0, 0, 0, z, 0, 0, 0, 0, 1);

    /// <summary>
    /// Creates a rotation matrix around the X axis (radians).
    /// </summary>
    /// <param name="radians">
    /// Rotation angle in radians.
    /// </param>
    /// <returns>
    /// A rotation matrix.
    /// </returns>
    public Matrix CreateRotationX(float radians)
    {
        float c = MathF.Cos(radians);
        float s = MathF.Sin(radians);
        return new Matrix(1, 0, 0, 0, 0, c, -s, 0, 0, s, c, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// Creates a rotation matrix around the Y axis (radians).
    /// </summary>
    /// <param name="radians">
    /// Rotation angle in radians.
    /// </param>
    /// <returns>
    /// A rotation matrix.
    /// </returns>
    public Matrix CreateRotationY(float radians)
    {
        float c = MathF.Cos(radians);
        float s = MathF.Sin(radians);
        return new Matrix(c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// Creates a rotation matrix around the Z axis (radians).
    /// </summary>
    /// <param name="radians">
    /// Rotation angle in radians.
    /// </param>
    /// <returns>
    /// A rotation matrix.
    /// </returns>
    public Matrix CreateRotationZ(float radians)
    {
        float c = MathF.Cos(radians);
        float s = MathF.Sin(radians);
        return new Matrix(c, -s, 0, 0, s, c, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    }

    /// <summary>
    /// Creates a rotation matrix from a quaternion.
    /// </summary>
    /// <param name="q">
    /// Source quaternion.
    /// </param>
    /// <returns>
    /// A rotation matrix.
    /// </returns>
    public Matrix CreateFromQuaternion(Quaternion q)
    {
        float xx = q.x * q.x;
        float yy = q.y * q.y;
        float zz = q.z * q.z;
        float xy = q.x * q.y;
        float xz = q.x * q.z;
        float yz = q.y * q.z;
        float wx = q.w * q.x;
        float wy = q.w * q.y;
        float wz = q.w * q.z;

        return new Matrix(
            1 - 2 * (yy + zz),
            2 * (xy - wz),
            2 * (xz + wy),
            0,
            2 * (xy + wz),
            1 - 2 * (xx + zz),
            2 * (yz - wx),
            0,
            2 * (xz - wy),
            2 * (yz + wx),
            1 - 2 * (xx + yy),
            0,
            0,
            0,
            0,
            1
        );
    }

    /// <summary>
    /// Creates a left-handed, perspective projection matrix ( depth range 0..1).
    /// </summary>
    /// <param name="fov">
    /// Vertical field of view in radians.
    /// </param>
    /// <param name="aspect">
    /// Viewport aspect ratio (width / height).
    /// </param>
    /// <param name="near">
    /// Near plane distance (positive).
    /// </param>
    /// <param name="far">
    /// Far plane distance (positive).
    /// </param>
    /// <returns>
    /// A perspective projection matrix.
    /// </returns>
    public Matrix CreatePerspectiveFieldOfView(
        float fov,
        float aspect,
        float near,
        float far
    ) {
        float f  = 1f / MathF.Tan(fov * 0.5f);
        float nf = 1f / (far - near);

        return new Matrix(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, far * nf, -near * far * nf, 0, 0, 1, 0);
    }

    /// <summary>
    /// Creates a right-handed, perspective projection matrix (depth range 0..1).
    /// </summary>
    /// <param name="fov">
    /// The fov consumed by create perspective field of view rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="aspect">
    /// The aspect consumed by create perspective field of view rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="near">
    /// The near consumed by create perspective field of view rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="far">
    /// The far consumed by create perspective field of view rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated matrix that represents the completed operation.
    /// </returns>
    public Matrix CreatePerspectiveFieldOfViewRH(
        float fov,
        float aspect,
        float near,
        float far
    ) {
        float f = 1f / MathF.Tan(fov * 0.5f);
        float nf = 1f / (near - far);

        return new Matrix(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, far * nf, near * far * nf, 0, 0, -1, 0);
    }

    /// <summary>
    /// Creates an orthographic projection matrix (depth range 0..1).
    /// </summary>
    /// <param name="width">
    /// View width.
    /// </param>
    /// <param name="height">
    /// View height.
    /// </param>
    /// <param name="near">
    /// Near plane in camera space.
    /// </param>
    /// <param name="far">
    /// Far plane in camera space.
    /// </param>
    /// <returns>
    /// An orthographic projection matrix.
    /// </returns>
    public Matrix CreateOrthographic(
        float width,
        float height,
        float near,
        float far
    ) => CreateOrthographicOffCenter(-width * 0.5f, width * 0.5f, -height * 0.5f, height * 0.5f, near, far);

    /// <summary>
    /// Creates an off-center orthographic projection matrix (depth range 0..1).
    /// </summary>
    /// <param name="left">
    /// Left plane.
    /// </param>
    /// <param name="right">
    /// Right plane.
    /// </param>
    /// <param name="bottom">
    /// Bottom plane.
    /// </param>
    /// <param name="top">
    /// Top plane.
    /// </param>
    /// <param name="near">
    /// Near plane.
    /// </param>
    /// <param name="far">
    /// Far plane.
    /// </param>
    /// <returns>
    /// An orthographic projection matrix.
    /// </returns>
    public Matrix CreateOrthographicOffCenter(
        float left,
        float right,
        float bottom,
        float top,
        float near,
        float far
    ) {
        float m00 = 2f / (right - left);
        float m11 = 2f / (top - bottom);
        float m22 = 1f / (far - near);
        float m14 = -(right + left) / (right - left);
        float m24 = -(top + bottom) / (top - bottom);
        float m34 = -near / (far - near);

        return new Matrix(m00, 0,   0,   m14, 0,   m11, 0,   m24, 0,   0,   m22, m34, 0,   0,   0,   1);
    }

    /// <summary>
    /// Creates a left-handed view matrix that looks from <paramref name="eye"/> to <paramref name="target"/>.
    /// </summary>
    /// <param name="eye">
    /// Camera position in world space.
    /// </param>
    /// <param name="target">
    /// Target position in world space.
    /// </param>
    /// <param name="up">
    /// Up direction in world space.
    /// </param>
    /// <returns>
    /// A view matrix.
    /// </returns>
    public Matrix CreateLookAt(
        Vector3 eye,
        Vector3 target,
        Vector3 up
    ) {
        // LH: forward points from eye to target
        // forward (+Z)
        Vector3 z = (target - eye).normalized;
        // right
        Vector3 x = up.Cross(z).normalized;
        // up
        Vector3 y = z.Cross(x);

        return new Matrix(
            x.x,
            x.y,
            x.z,
            -x.Dot(eye),
            y.x,
            y.y,
            y.z,
            -y.Dot(eye),
            z.x,
            z.y,
            z.z,
            -z.Dot(eye),
            0,
            0,
            0,
            1
        );
    }

    /// <summary>
    /// Creates a right-handed view matrix that looks from <paramref name="eye"/> to <paramref name="target"/>.
    /// </summary>
    /// <param name="eye">
    /// The eye consumed by create look at rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="target">
    /// The existing target that receives the validated result.
    /// </param>
    /// <param name="up">
    /// The up consumed by create look at rh; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated matrix that represents the completed operation.
    /// </returns>
    public Matrix CreateLookAtRH(
        Vector3 eye,
        Vector3 target,
        Vector3 up
    ) {
        // RH: forward points from eye to target but is -Z in view space
        // forward (-Z)
        Vector3 z = (eye - target).normalized;
        // right
        Vector3 x = up.Cross(z).normalized;
        // up
        Vector3 y = z.Cross(x);

        return new Matrix(
            x.x,
            x.y,
            x.z,
            -x.Dot(eye),
            y.x,
            y.y,
            y.z,
            -y.Dot(eye),
            z.x,
            z.y,
            z.z,
            -z.Dot(eye),
            0,
            0,
            0,
            1
        );
    }
}
