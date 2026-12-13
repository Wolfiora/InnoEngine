using System;
using Xunit;
using Inno.Core.Mathematics;

namespace Inno.Core.Mathematics.Tests;

public sealed class VectorMatrixTests
{
    private readonly Vector3Basis m_axes = new();
    private readonly Vector2Basis m_plane = new();
    private readonly RotationFactory m_rotations = new();
    private readonly MathHelper m_scalars = new();
    private readonly MatrixFactory m_matrices = new();

    [Fact]
    public void Vector2QuaternionTransformPreservesLengthForZRotation()
    {
        Quaternion rotation = m_rotations.CreateFromAxisAngle(m_axes.forward, MathF.PI * 0.5f);

        Vector2 result = m_plane.unitX.Transform(rotation);

        Assert.InRange(result.x, -0.00001f, 0.00001f);
        Assert.InRange(result.y, 0.99999f, 1.00001f);
        Assert.InRange(result.Length(), 0.99999f, 1.00001f);
    }

    [Fact]
    public void EulerAnglesXYZRoundTripsCompoundRotation()
    {
        var source = new Vector3(0.31f, -0.47f, 0.83f);

        Quaternion original = m_rotations.FromEulerAnglesXYZ(source).normalized;
        Quaternion roundTrip = m_rotations.FromEulerAnglesXYZ(original.ToEulerAnglesXYZ()).normalized;

        float alignment = MathF.Abs(
            original.x * roundTrip.x
            + original.y * roundTrip.y
            + original.z * roundTrip.z
            + original.w * roundTrip.w
        );
        Assert.InRange(alignment, 0.99999f, 1.00001f);
    }

    [Fact]
    public void Vector2LengthSquaredMatchesDot()
    {
        var v = new Vector2(3f, 4f);
        float dot = v.Dot(v);
        Assert.True(m_scalars.AlmostEquals(25f, dot));
        Assert.True(m_scalars.AlmostEquals(25f, v.LengthSquared()));
        Assert.True(m_scalars.AlmostEquals(5f, v.Length()));
    }

    [Fact]
    public void Vector3CrossIsOrthogonal()
    {
        var a = new Vector3(1f, 0f, 0f);
        var b = new Vector3(0f, 1f, 0f);
        Vector3 c = a.Cross(b);

        Assert.True(m_scalars.AlmostEquals(0f, a.Dot(c)));
        Assert.True(m_scalars.AlmostEquals(0f, b.Dot(c)));
        Assert.True(m_scalars.AlmostEquals(0f, c.x));
        Assert.True(m_scalars.AlmostEquals(0f, c.y));
        Assert.True(m_scalars.AlmostEquals(1f, c.z));
    }

    [Fact]
    public void Vector3TransformNormalIgnoresTranslation()
    {
        var normal = new Vector3(0f, 1f, 0f);
        Matrix translation = m_matrices.CreateTranslation(10f, 20f, 30f);
        Vector3 result = normal.TransformNormal(translation);

        Assert.True(m_scalars.AlmostEquals(normal.x, result.x));
        Assert.True(m_scalars.AlmostEquals(normal.y, result.y));
        Assert.True(m_scalars.AlmostEquals(normal.z, result.z));
    }

    [Fact]
    public void Vector2AngleSignedAngle()
    {
        var right = new Vector2(1f, 0f);
        var up = new Vector2(0f, 1f);
        float angle = right.Angle(up);
        float signed = right.SignedAngle(up);

        Assert.True(m_scalars.AlmostEquals(MathF.PI * 0.5f, angle));
        Assert.True(m_scalars.AlmostEquals(MathF.PI * 0.5f, signed));
    }

    [Fact]
    public void MatrixMultiplyColumnVectorOrder()
    {
        Matrix scale = m_matrices.CreateScale(2f);
        Matrix translate = m_matrices.CreateTranslation(1f, 0f, 0f);
        Matrix combined = translate * scale;

        var v = new Vector3(1f, 0f, 0f);
        Vector3 result = v.Transform(combined);

        Assert.True(m_scalars.AlmostEquals(3f, result.x));
        Assert.True(m_scalars.AlmostEquals(0f, result.y));
        Assert.True(m_scalars.AlmostEquals(0f, result.z));
    }

    [Fact]
    public void MatrixDeterminantInvertRoundtrip()
    {
        Matrix m = m_matrices.CreateTranslation(1f, 2f, 3f) * m_matrices.CreateScale(2f, 3f, 4f);
        float det = m.Determinant();
        Assert.True(m_scalars.AlmostEquals(24f, det));

        Matrix inv = m.Invert();
        Matrix identity = m * inv;
        Assert.True(identity == m_matrices.identity);
    }

    [Fact]
    public void MatrixDecomposeRoundtrip()
    {
        var scale = new Vector3(2f, 3f, 4f);
        Quaternion rotation = m_rotations.FromEulerAnglesXYZ(new Vector3(0.2f, 0.3f, 0.4f));
        var translation = new Vector3(5f, 6f, 7f);
        Matrix m = m_matrices.CreateTranslation(translation) * m_matrices.CreateFromQuaternion(rotation) * m_matrices.CreateScale(scale);

        bool success = m.Decompose(out Vector3 outScale, out Quaternion outRotation, out Vector3 outTranslation);
        Assert.True(success);
        Assert.True(outTranslation == translation);
        Assert.True(m_scalars.AlmostEquals(scale.x, outScale.x));
        Assert.True(m_scalars.AlmostEquals(scale.y, outScale.y));
        Assert.True(m_scalars.AlmostEquals(scale.z, outScale.z));

        Matrix rotMatrix = outRotation.ToMatrix();
        Matrix expected = rotation.ToMatrix();
        Assert.True(rotMatrix == expected);
    }

    [Fact]
    public void MatrixDecomposePreservesReflectedTransform()
    {
        var scale = new Vector3(-2f, 3f, 4f);
        Quaternion rotation = m_rotations.FromEulerAnglesXYZ(new Vector3(0.2f, 0.3f, 0.4f));
        var translation = new Vector3(5f, 6f, 7f);
        Matrix matrix = m_matrices.CreateTranslation(translation)
                        * m_matrices.CreateFromQuaternion(rotation)
                        * m_matrices.CreateScale(scale);

        Assert.True(
            matrix.Decompose(out Vector3 resultScale, out Quaternion resultRotation, out Vector3 resultTranslation)
        );
        Matrix reconstructed = m_matrices.CreateTranslation(resultTranslation)
                               * m_matrices.CreateFromQuaternion(resultRotation)
                               * m_matrices.CreateScale(resultScale);
        Assert.True(matrix == reconstructed);
    }

    [Fact]
    public void MatrixLookAtRHIdentityForMinusZ()
    {
        var eye = new Vector3(0f, 0f, 0f);
        var target = new Vector3(0f, 0f, -1f);
        var up = new Vector3(0f, 1f, 0f);
        Matrix view = m_matrices.CreateLookAtRH(eye, target, up);

        Assert.True(view == m_matrices.identity);
    }

    [Fact]
    public void MatrixPerspectiveRHMapsNearFar()
    {
        float near = 0.1f;
        float far = 10f;
        Matrix proj = m_matrices.CreatePerspectiveFieldOfViewRH(MathF.PI / 2f, 1f, near, far);

        var vNear = new Vector4(0f, 0f, -near, 1f);
        var vFar = new Vector4(0f, 0f, -far, 1f);

        Vector3 pNear = vNear.Transform(proj).ProjectToVector3();
        Vector3 pFar = vFar.Transform(proj).ProjectToVector3();

        Assert.True(m_scalars.AlmostEquals(0f, pNear.z));
        Assert.True(m_scalars.AlmostEquals(1f, pFar.z));
    }

    [Fact]
    public void MatrixPerspectiveLHMapsNearFar()
    {
        float near = 0.1f;
        float far = 10f;
        Matrix projection = m_matrices.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, near, far);

        Vector3 projectedNear = (projection * new Vector4(0f, 0f, near, 1f)).ProjectToVector3();
        Vector3 projectedFar = (projection * new Vector4(0f, 0f, far, 1f)).ProjectToVector3();

        Assert.True(m_scalars.AlmostEquals(0f, projectedNear.z));
        Assert.True(m_scalars.AlmostEquals(1f, projectedFar.z));
    }

    [Fact]
    public void MatrixLookAtLHRotatesWorldIntoCameraAxes()
    {
        Matrix view = m_matrices.CreateLookAt(m_axes.zero, m_axes.right, m_axes.up);

        Vector3 forward = m_axes.right.Transform(view);
        Vector3 right = m_axes.back.Transform(view);

        Assert.True(forward == m_axes.forward);
        Assert.True(right == m_axes.right);
    }

    [Fact]
    public void MatrixOrthographicOffCenterMapsEdges()
    {
        Matrix ortho = m_matrices.CreateOrthographicOffCenter(-2f, 2f, -1f, 1f, 0f, 10f);

        Vector3 left = new Vector4(-2f, 0f, 0f, 1f).Transform(ortho).ProjectToVector3();
        Vector3 right = new Vector4(2f, 0f, 0f, 1f).Transform(ortho).ProjectToVector3();

        Assert.True(m_scalars.AlmostEquals(-1f, left.x));
        Assert.True(m_scalars.AlmostEquals(1f, right.x));
    }

    [Fact]
    public void MatrixToColumnMajorArrayLayout()
    {
        var m = new Matrix(1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f, 11f, 12f, 13f, 14f, 15f, 16f);

        float[] data = m.ToColumnMajorArray();

        Assert.Equal(16, data.Length);
        Assert.True(m_scalars.AlmostEquals(1f, data[0]));
        Assert.True(m_scalars.AlmostEquals(5f, data[1]));
        Assert.True(m_scalars.AlmostEquals(9f, data[2]));
        Assert.True(m_scalars.AlmostEquals(13f, data[3]));
        Assert.True(m_scalars.AlmostEquals(2f, data[4]));
        Assert.True(m_scalars.AlmostEquals(6f, data[5]));
        Assert.True(m_scalars.AlmostEquals(10f, data[6]));
        Assert.True(m_scalars.AlmostEquals(14f, data[7]));
    }

    [Fact]
    public void QuaternionNormalizeUnitLength()
    {
        var q = new Quaternion(1f, 2f, 3f, 4f);
        Quaternion n = q.Normalize();
        float len = n.Length();
        Assert.True(m_scalars.AlmostEquals(1f, len));
    }

    [Fact]
    public void QuaternionFromRotationMatrixRoundtrip()
    {
        Quaternion q = m_rotations.FromEulerAnglesXYZ(new Vector3(0.25f, 0.5f, 1.1f));
        Matrix m = q.ToMatrix();
        Quaternion q2 = m_rotations.FromRotationMatrix(m);
        if (Dot(q, q2) < 0f)
        {
            q2 = new Quaternion(-q2.x, -q2.y, -q2.z, -q2.w);
        }

        const float EPSILON = 1e-3f;
        Assert.True(MathF.Abs(q.x - q2.x) < EPSILON);
        Assert.True(MathF.Abs(q.y - q2.y) < EPSILON);
        Assert.True(MathF.Abs(q.z - q2.z) < EPSILON);
        Assert.True(MathF.Abs(q.w - q2.w) < EPSILON);
    }

    [Fact]
    public void MathHelperClampSaturateIsFinite()
    {
        Assert.True(m_scalars.AlmostEquals(0.5f, m_scalars.Clamp(0.5f, 0f, 1f)));
        Assert.True(m_scalars.AlmostEquals(1f, m_scalars.Clamp(2f, 0f, 1f)));
        Assert.True(m_scalars.AlmostEquals(0f, m_scalars.Saturate(-2f)));
        Assert.True(m_scalars.IsFinite(1f));
        Assert.False(m_scalars.IsFinite(float.PositiveInfinity));
    }

    private static float Dot(
        Quaternion a,
        Quaternion b
    ) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;
}
