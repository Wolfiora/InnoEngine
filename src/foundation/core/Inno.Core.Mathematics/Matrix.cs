using System;
using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Serialization;

namespace Inno.Core.Mathematics;

/// <summary>
/// Represents a mutable four-by-four transformation matrix using column-vector multiplication.
/// </summary>
/// <remarks>
/// Conventions used by this type:
/// <list type="bullet">
///   <item><description><b>Column-vector math</b>: points/vectors are treated as column vectors on the right: <c>v' = M * v</c>.</description></item>
///   <item><description><b>Translation is stored in the last column</b>: (m14, m24, m34).</description></item>
///   <item><description>Matrix multiplication follows standard form: <c>C = A * B</c> (apply B then A in column-vector convention: <c>A * (B * v)</c>).</description></item>
/// </list>
/// <para>
/// Note on handedness:
/// This <see cref="Matrix"/> type is <b>handedness-agnostic</b>. Handedness is determined by the specific factory
/// (e.g. <see cref="MatrixFactory.CreateLookAt"/> and <see cref="MatrixFactory.CreatePerspectiveFieldOfView"/> are currently <b>left-handed</b>).
/// If your engine convention is right-handed (-Z forward), add/use explicit RH variants (e.g. CreateLookAtRH / CreatePerspectiveFieldOfViewRH).
/// </para>
/// </remarks>
[DataContract]
public struct Matrix : IEquatable<Matrix>
{
    /// <summary>
    /// Row 1, Column 1.
    /// </summary>
    [DataMember]
    public float m11;

    /// <summary>
    /// Row 1, Column 2.
    /// </summary>
    [DataMember]
    public float m12;

    /// <summary>
    /// Row 1, Column 3.
    /// </summary>
    [DataMember]
    public float m13;

    /// <summary>
    /// Row 1, Column 4.
    /// </summary>
    [DataMember]
    public float m14;

    /// <summary>
    /// Row 2, Column 1.
    /// </summary>
    [DataMember]
    public float m21;

    /// <summary>
    /// Row 2, Column 2.
    /// </summary>
    [DataMember]
    public float m22;

    /// <summary>
    /// Row 2, Column 3.
    /// </summary>
    [DataMember]
    public float m23;

    /// <summary>
    /// Row 2, Column 4.
    /// </summary>
    [DataMember]
    public float m24;

    /// <summary>
    /// Row 3, Column 1.
    /// </summary>
    [DataMember]
    public float m31;

    /// <summary>
    /// Row 3, Column 2.
    /// </summary>
    [DataMember]
    public float m32;

    /// <summary>
    /// Row 3, Column 3.
    /// </summary>
    [DataMember]
    public float m33;

    /// <summary>
    /// Row 3, Column 4.
    /// </summary>
    [DataMember]
    public float m34;

    /// <summary>
    /// Row 4, Column 1 (translation X component for affine transforms).
    /// </summary>
    [DataMember]
    public float m41;

    /// <summary>
    /// Row 4, Column 2 (translation Y component for affine transforms).
    /// </summary>
    [DataMember]
    public float m42;

    /// <summary>
    /// Row 4, Column 3 (translation Z component for affine transforms).
    /// </summary>
    [DataMember]
    public float m43;

    /// <summary>
    /// Row 4, Column 4.
    /// </summary>
    [DataMember]
    public float m44;

    /// <summary>
    /// Initializes a 4x4 matrix with explicit row-major elements.
    /// </summary>
    /// <param name="m11">
    /// Row 1, Column 1.
    /// </param>
    /// <param name="m12">
    /// Row 1, Column 2.
    /// </param>
    /// <param name="m13">
    /// Row 1, Column 3.
    /// </param>
    /// <param name="m14">
    /// Row 1, Column 4.
    /// </param>
    /// <param name="m21">
    /// Row 2, Column 1.
    /// </param>
    /// <param name="m22">
    /// Row 2, Column 2.
    /// </param>
    /// <param name="m23">
    /// Row 2, Column 3.
    /// </param>
    /// <param name="m24">
    /// Row 2, Column 4.
    /// </param>
    /// <param name="m31">
    /// Row 3, Column 1.
    /// </param>
    /// <param name="m32">
    /// Row 3, Column 2.
    /// </param>
    /// <param name="m33">
    /// Row 3, Column 3.
    /// </param>
    /// <param name="m34">
    /// Row 3, Column 4.
    /// </param>
    /// <param name="m41">
    /// Row 4, Column 1.
    /// </param>
    /// <param name="m42">
    /// Row 4, Column 2.
    /// </param>
    /// <param name="m43">
    /// Row 4, Column 3.
    /// </param>
    /// <param name="m44">
    /// Row 4, Column 4.
    /// </param>
    public Matrix(
        float m11,
        float m12,
        float m13,
        float m14,
        float m21,
        float m22,
        float m23,
        float m24,
        float m31,
        float m32,
        float m33,
        float m34,
        float m41,
        float m42,
        float m43,
        float m44
    ) {
        this.m11 = m11; this.m12 = m12; this.m13 = m13; this.m14 = m14;
        this.m21 = m21; this.m22 = m22; this.m23 = m23; this.m24 = m24;
        this.m31 = m31; this.m32 = m32; this.m33 = m33; this.m34 = m34;
        this.m41 = m41; this.m42 = m42; this.m43 = m43; this.m44 = m44;
    }

    /// <summary>
    /// Copies matrix elements into an array in column-major order.
    /// Useful for APIs like bgfx that expect column-major float[16].
    /// </summary>
    /// <param name="destination">
    /// Destination array.
    /// </param>
    /// <param name="startIndex">
    /// Start index in the destination array.
    /// </param>
    public void CopyToColumnMajor(
        float[] destination,
        int startIndex = 0
    ) {
        ArgumentNullException.ThrowIfNull(destination);

        if (startIndex < 0 || destination.Length - startIndex < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        destination[startIndex + 0] = m11;
        destination[startIndex + 1] = m21;
        destination[startIndex + 2] = m31;
        destination[startIndex + 3] = m41;
        destination[startIndex + 4] = m12;
        destination[startIndex + 5] = m22;
        destination[startIndex + 6] = m32;
        destination[startIndex + 7] = m42;
        destination[startIndex + 8] = m13;
        destination[startIndex + 9] = m23;
        destination[startIndex + 10] = m33;
        destination[startIndex + 11] = m43;
        destination[startIndex + 12] = m14;
        destination[startIndex + 13] = m24;
        destination[startIndex + 14] = m34;
        destination[startIndex + 15] = m44;
    }

    /// <summary>
    /// Returns a new array containing matrix elements in column-major order.
    /// </summary>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public float[] ToColumnMajorArray()
    {
        var data = new float[16];
        CopyToColumnMajor(data, 0);
        return data;
    }

    /// <summary>
    /// Determines whether this instance is equal to another matrix.
    /// </summary>
    /// <param name="other">
    /// Other matrix.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if equal.
    /// </returns>
    public bool Equals(Matrix other) => this == other;

    /// <summary>
    /// Determines whether this instance and the supplied value represent the same logical state.
    /// </summary>
    /// <param name="obj">
    /// The object to compare with this instance.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when both values represent the same logical state; otherwise, <see langword="false"/>.
    /// </returns>
    public override bool Equals(object? obj) => obj is Matrix other && Equals(other);

    /// <summary>
    /// Computes a hash code from the fields that participate in logical equality.
    /// </summary>
    /// <returns>
    /// A hash code consistent with the implemented equality contract.
    /// </returns>
    public override int GetHashCode()
        => m11.GetHashCode() + m12.GetHashCode() + m13.GetHashCode() + m14.GetHashCode()
           + m21.GetHashCode() + m22.GetHashCode() + m23.GetHashCode() + m24.GetHashCode()
           + m31.GetHashCode() + m32.GetHashCode() + m33.GetHashCode() + m34.GetHashCode()
           + m41.GetHashCode() + m42.GetHashCode() + m43.GetHashCode() + m44.GetHashCode();

    /// <summary>
    /// Returns a multi-line string representation of the matrix in row-major layout.
    /// </summary>
    /// <returns>
    /// The human-readable representation of this value.
    /// </returns>
    public override string ToString()
        => $"[{m11}, {m12}, {m13}, {m14}]\n"
           + $"[{m21}, {m22}, {m23}, {m24}]\n"
           + $"[{m31}, {m32}, {m33}, {m34}]\n"
           + $"[{m41}, {m42}, {m43}, {m44}]";

    /// <summary>
    /// Multiplies two matrices using standard matrix multiplication.
    /// </summary>
    /// <param name="b">
    /// Right operand.
    /// </param>
    /// <returns>
    /// The product matrix <c>a * b</c>.
    /// </returns>
    public Matrix Multiply(Matrix b)
    {
        var simd = new SimdMath();
        if (Sse.IsSupported || AdvSimd.IsSupported)
        {
            Vector128<float> col0 = Vector128.Create(b.m11, b.m21, b.m31, b.m41);
            Vector128<float> col1 = Vector128.Create(b.m12, b.m22, b.m32, b.m42);
            Vector128<float> col2 = Vector128.Create(b.m13, b.m23, b.m33, b.m43);
            Vector128<float> col3 = Vector128.Create(b.m14, b.m24, b.m34, b.m44);

            Vector128<float> row0 = Vector128.Create(m11, m12, m13, m14);
            Vector128<float> row1 = Vector128.Create(m21, m22, m23, m24);
            Vector128<float> row2 = Vector128.Create(m31, m32, m33, m34);
            Vector128<float> row3 = Vector128.Create(m41, m42, m43, m44);

            return new Matrix(
                simd.Dot4(row0, col0),
                simd.Dot4(row0, col1),
                simd.Dot4(row0, col2),
                simd.Dot4(row0, col3),

                simd.Dot4(row1, col0),
                simd.Dot4(row1, col1),
                simd.Dot4(row1, col2),
                simd.Dot4(row1, col3),

                simd.Dot4(row2, col0),
                simd.Dot4(row2, col1),
                simd.Dot4(row2, col2),
                simd.Dot4(row2, col3),

                simd.Dot4(row3, col0),
                simd.Dot4(row3, col1),
                simd.Dot4(row3, col2),
                simd.Dot4(row3, col3)
            );
        }

        return new Matrix(
            m11 * b.m11 + m12 * b.m21 + m13 * b.m31 + m14 * b.m41,
            m11 * b.m12 + m12 * b.m22 + m13 * b.m32 + m14 * b.m42,
            m11 * b.m13 + m12 * b.m23 + m13 * b.m33 + m14 * b.m43,
            m11 * b.m14 + m12 * b.m24 + m13 * b.m34 + m14 * b.m44,

            m21 * b.m11 + m22 * b.m21 + m23 * b.m31 + m24 * b.m41,
            m21 * b.m12 + m22 * b.m22 + m23 * b.m32 + m24 * b.m42,
            m21 * b.m13 + m22 * b.m23 + m23 * b.m33 + m24 * b.m43,
            m21 * b.m14 + m22 * b.m24 + m23 * b.m34 + m24 * b.m44,

            m31 * b.m11 + m32 * b.m21 + m33 * b.m31 + m34 * b.m41,
            m31 * b.m12 + m32 * b.m22 + m33 * b.m32 + m34 * b.m42,
            m31 * b.m13 + m32 * b.m23 + m33 * b.m33 + m34 * b.m43,
            m31 * b.m14 + m32 * b.m24 + m33 * b.m34 + m34 * b.m44,

            m41 * b.m11 + m42 * b.m21 + m43 * b.m31 + m44 * b.m41,
            m41 * b.m12 + m42 * b.m22 + m43 * b.m32 + m44 * b.m42,
            m41 * b.m13 + m42 * b.m23 + m43 * b.m33 + m44 * b.m43,
            m41 * b.m14 + m42 * b.m24 + m43 * b.m34 + m44 * b.m44
        );
    }

    /// <summary>
    /// Returns the determinant of the matrix.
    /// </summary>
    /// <returns>
    /// The scalar result calculated from the supplied inputs.
    /// </returns>
    public float Determinant()
    {
        float a00 = m11;
        float a01 = m12;
        float a02 = m13;
        float a03 = m14;
        float a10 = m21;
        float a11 = m22;
        float a12 = m23;
        float a13 = m24;
        float a20 = m31;
        float a21 = m32;
        float a22 = m33;
        float a23 = m34;
        float a30 = m41;
        float a31 = m42;
        float a32 = m43;
        float a33 = m44;

        float b00 = a00 * a11 - a01 * a10;
        float b01 = a00 * a12 - a02 * a10;
        float b02 = a00 * a13 - a03 * a10;
        float b03 = a01 * a12 - a02 * a11;
        float b04 = a01 * a13 - a03 * a11;
        float b05 = a02 * a13 - a03 * a12;
        float b06 = a20 * a31 - a21 * a30;
        float b07 = a20 * a32 - a22 * a30;
        float b08 = a20 * a33 - a23 * a30;
        float b09 = a21 * a32 - a22 * a31;
        float b10 = a21 * a33 - a23 * a31;
        float b11 = a22 * a33 - a23 * a32;

        return b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
    }

    /// <summary>
    /// Decomposes a matrix into scale, rotation and translation.
    /// </summary>
    /// <param name="scale">
    /// Receives basis-column lengths, with the X sign negated for a negative determinant.
    /// </param>
    /// <param name="rotation">
    /// Receives the rotation derived from normalized basis columns, or identity when a scale is too small.
    /// </param>
    /// <param name="translation">
    /// Receives the last-column XYZ translation.
    /// </param>
    /// <returns>
    /// False when a basis-column length is at most the default tolerance; otherwise true.
    /// Success does not certify that a matrix with shear or perspective is a pure TRS transform.
    /// </returns>
    public bool Decompose(
        out Vector3 scale,
        out Quaternion rotation,
        out Vector3 translation
    ) {
        var rotations = new RotationFactory();
        translation = new Vector3(m14, m24, m34);

        var col0 = new Vector3(m11, m21, m31);
        var col1 = new Vector3(m12, m22, m32);
        var col2 = new Vector3(m13, m23, m33);

        float sx = col0.Length();
        float sy = col1.Length();
        float sz = col2.Length();

        scale = new Vector3(sx, sy, sz);

        if (sx <= MathHelper.TOLERANCE || sy <= MathHelper.TOLERANCE || sz <= MathHelper.TOLERANCE)
        {
            rotation = new Quaternion(0, 0, 0, 1);
            return false;
        }

        if (Determinant() < 0f)
        {
            scale.x = -scale.x;
        }

        var rot = new Matrix(
            col0.x / scale.x,
            col1.x / scale.y,
            col2.x / scale.z,
            0f,
            col0.y / scale.x,
            col1.y / scale.y,
            col2.y / scale.z,
            0f,
            col0.z / scale.x,
            col1.z / scale.y,
            col2.z / scale.z,
            0f,
            0f,
            0f,
            0f,
            1f
        );

        rotation = rotations.FromRotationMatrix(rot);
        return true;
    }

    /// <summary>
    /// Extracts the 2D-affine portion of a matrix (XY basis + XY translation).
    /// </summary>
    /// <returns>
    /// A matrix representing the 2D transform embedded in this value.
    /// </returns>
    public Matrix Extract2DTransform() => new Matrix(m11, m12, 0, m14, m21, m22, 0, m24, 0, 0, 1, 0, 0, 0, 0, 1);

    /// <summary>
    /// Returns the transpose of a matrix.
    /// </summary>
    /// <returns>
    /// Transposed matrix.
    /// </returns>
    public Matrix Transpose()
        => new Matrix(m11, m21, m31, m41, m12, m22, m32, m42, m13, m23, m33, m43, m14, m24, m34, m44);

    /// <summary>
    /// Returns the inverse, or identity when the absolute determinant is below the default tolerance.
    /// </summary>
    /// <returns>
    /// Inverse matrix, or <see cref="MatrixFactory.identity"/> when the absolute determinant is less than <see cref="MathHelper.TOLERANCE"/>.
    /// </returns>
    public Matrix Invert()
    {
        var matrices = new MatrixFactory();
        float a00 = m11;
        float a01 = m12;
        float a02 = m13;
        float a03 = m14;
        float a10 = m21;
        float a11 = m22;
        float a12 = m23;
        float a13 = m24;
        float a20 = m31;
        float a21 = m32;
        float a22 = m33;
        float a23 = m34;
        float a30 = m41;
        float a31 = m42;
        float a32 = m43;
        float a33 = m44;

        float b00 = a00 * a11 - a01 * a10;
        float b01 = a00 * a12 - a02 * a10;
        float b02 = a00 * a13 - a03 * a10;
        float b03 = a01 * a12 - a02 * a11;
        float b04 = a01 * a13 - a03 * a11;
        float b05 = a02 * a13 - a03 * a12;
        float b06 = a20 * a31 - a21 * a30;
        float b07 = a20 * a32 - a22 * a30;
        float b08 = a20 * a33 - a23 * a30;
        float b09 = a21 * a32 - a22 * a31;
        float b10 = a21 * a33 - a23 * a31;
        float b11 = a22 * a33 - a23 * a32;

        float det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
        if (MathF.Abs(det) < MathHelper.TOLERANCE)
        {
            return matrices.identity;
        }

        float invDet = 1f / det;

        return new Matrix(
            (a11 * b11 - a12 * b10 + a13 * b09) * invDet,
            (-a01 * b11 + a02 * b10 - a03 * b09) * invDet,
            (a31 * b05 - a32 * b04 + a33 * b03) * invDet,
            (-a21 * b05 + a22 * b04 - a23 * b03) * invDet,

            (-a10 * b11 + a12 * b08 - a13 * b07) * invDet,
            (a00 * b11 - a02 * b08 + a03 * b07) * invDet,
            (-a30 * b05 + a32 * b02 - a33 * b01) * invDet,
            (a20 * b05 - a22 * b02 + a23 * b01) * invDet,

            (a10 * b10 - a11 * b08 + a13 * b06) * invDet,
            (-a00 * b10 + a01 * b08 - a03 * b06) * invDet,
            (a30 * b04 - a31 * b02 + a33 * b00) * invDet,
            (-a20 * b04 + a21 * b02 - a23 * b00) * invDet,

            (-a10 * b09 + a11 * b07 - a12 * b06) * invDet,
            (a00 * b09 - a01 * b07 + a02 * b06) * invDet,
            (-a30 * b03 + a31 * b01 - a32 * b00) * invDet,
            (a20 * b03 - a21 * b01 + a22 * b00) * invDet
        );
    }

    /// <summary>
    /// Multiplies two matrices.
    /// </summary>
    /// <param name="a">
    /// Left operand.
    /// </param>
    /// <param name="b">
    /// Right operand.
    /// </param>
    /// <returns>
    /// The product matrix.
    /// </returns>
    public static Matrix operator *(
        Matrix a,
        Matrix b
    ) => a.Multiply(b);

    /// <summary>
    /// Tests matrices for approximate equality (per-element).
    /// </summary>
    /// <param name="matrix1">
    /// First matrix.
    /// </param>
    /// <param name="matrix2">
    /// Second matrix.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if all elements are approximately equal.
    /// </returns>
    public static bool operator ==(
        Matrix matrix1,
        Matrix matrix2
    ) {
        var scalars = new MathHelper();
        return scalars.AlmostEquals(matrix1.m11, matrix2.m11)
               && scalars.AlmostEquals(matrix1.m12, matrix2.m12)
               && scalars.AlmostEquals(matrix1.m13, matrix2.m13)
               && scalars.AlmostEquals(matrix1.m14, matrix2.m14)
               && scalars.AlmostEquals(matrix1.m21, matrix2.m21)
               && scalars.AlmostEquals(matrix1.m22, matrix2.m22)
               && scalars.AlmostEquals(matrix1.m23, matrix2.m23)
               && scalars.AlmostEquals(matrix1.m24, matrix2.m24)
               && scalars.AlmostEquals(matrix1.m31, matrix2.m31)
               && scalars.AlmostEquals(matrix1.m32, matrix2.m32)
               && scalars.AlmostEquals(matrix1.m33, matrix2.m33)
               && scalars.AlmostEquals(matrix1.m34, matrix2.m34)
               && scalars.AlmostEquals(matrix1.m41, matrix2.m41)
               && scalars.AlmostEquals(matrix1.m42, matrix2.m42)
               && scalars.AlmostEquals(matrix1.m43, matrix2.m43)
               && scalars.AlmostEquals(matrix1.m44, matrix2.m44);
    }

    /// <summary>
    /// Tests matrices for inequality.
    /// </summary>
    /// <param name="a">
    /// First matrix.
    /// </param>
    /// <param name="b">
    /// Second matrix.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if matrices are not equal.
    /// </returns>
    public static bool operator !=(
        Matrix a,
        Matrix b
    ) => !(a == b);

    /// <summary>
    /// Converts to <see cref="System.Numerics.Matrix4x4"/> preserving element order.
    /// System.Numerics assumes row-major with row vectors, so transpose as needed for column-vector usage.
    /// </summary>
    /// <param name="m">
    /// Source matrix.
    /// </param>
    /// <returns>
    /// The validated system.numerics.matrix4x4 that represents the completed operation.
    /// </returns>
    public static implicit operator Matrix4x4(Matrix m)
        => new Matrix4x4(
            m.m11,
            m.m12,
            m.m13,
            m.m14,
            m.m21,
            m.m22,
            m.m23,
            m.m24,
            m.m31,
            m.m32,
            m.m33,
            m.m34,
            m.m41,
            m.m42,
            m.m43,
            m.m44
        );

    /// <summary>
    /// Converts from <see cref="System.Numerics.Matrix4x4"/> preserving element order.
    /// System.Numerics assumes row-major with row vectors, so transpose as needed for column-vector usage.
    /// </summary>
    /// <param name="m">
    /// Source matrix.
    /// </param>
    /// <returns>
    /// The validated matrix that represents the completed operation.
    /// </returns>
    public static implicit operator Matrix(Matrix4x4 m)
        => new Matrix
    {
        m11 = m.M11,
        m12 = m.M12,
        m13 = m.M13,
        m14 = m.M14,
        m21 = m.M21,
        m22 = m.M22,
        m23 = m.M23,
        m24 = m.M24,
        m31 = m.M31,
        m32 = m.M32,
        m33 = m.M33,
        m34 = m.M34,
        m41 = m.M41,
        m42 = m.M42,
        m43 = m.M43,
        m44 = m.M44
    };
}
