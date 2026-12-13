using System;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Rendering.Assets;

/// <summary>
/// Stores one native-serializable material value without a GPU binding.
/// </summary>
[StableTypeID("dc64bc3e-f26f-55e0-bffe-99e98bd95b4f")]
public struct MaterialValue
{
    /// <summary>
    /// Creates a scalar material value.
    /// </summary>
    /// <param name="value">
    /// Scalar value.
    /// </param>
    public MaterialValue(float value)
        : this(MaterialValueKind.Float, new Vector4(value, 0f, 0f, 0f), default, null, default) {}

    /// <summary>
    /// Creates a vector material value.
    /// </summary>
    /// <param name="value">
    /// Vector value.
    /// </param>
    public MaterialValue(Vector4 value)
        : this(MaterialValueKind.Vector, value, default, null, default) {}

    /// <summary>
    /// Creates a linear color material value.
    /// </summary>
    /// <param name="value">
    /// Color value.
    /// </param>
    public MaterialValue(Color value)
        : this(MaterialValueKind.Color, new Vector4(value.r, value.g, value.b, value.a), default, null, default) {}

    /// <summary>
    /// Creates a matrix material value.
    /// </summary>
    /// <param name="value">
    /// Four-by-four matrix value.
    /// </param>
    public MaterialValue(Matrix value)
        : this(MaterialValueKind.Matrix, default, value, null, default) {}

    /// <summary>
    /// Creates a texture material value.
    /// </summary>
    /// <param name="value">
    /// Texture asset reference.
    /// </param>
    /// <param name="sampler">
    /// Optional sampler state; linear clamp is used when omitted.
    /// </param>
    public MaterialValue(
        TextureAsset value,
        RenderSamplerState? sampler = null
    ) {
        ArgumentNullException.ThrowIfNull(value);
        this = new MaterialValue(
            MaterialValueKind.Texture,
            default,
            default,
            value,
            sampler ?? new RenderSamplerState(RenderSamplerFilter.Linear)
        );
    }

    private MaterialValue(
        MaterialValueKind kind,
        Vector4 vector,
        Matrix matrix,
        TextureAsset? texture,
        RenderSamplerState sampler
    ) {
        this.kind = kind;
        this.vector = vector;
        this.matrix = matrix;
        this.texture = texture;
        this.sampler = sampler;
    }

    /// <summary>
    /// Gets or sets the stored value kind.
    /// </summary>
    public MaterialValueKind kind { get; set; }

    /// <summary>
    /// Gets or sets scalar, vector, or color components.
    /// </summary>
    public Vector4 vector { get; set; }

    /// <summary>
    /// Gets or sets the matrix value.
    /// </summary>
    public Matrix matrix { get; set; }

    /// <summary>
    /// Gets or sets the texture reference.
    /// </summary>
    public TextureAsset? texture { get; set; }

    /// <summary>
    /// Gets or sets the sampler used when this value stores a texture.
    /// </summary>
    public RenderSamplerState sampler { get; set; }
}

/// <summary>
/// Identifies the neutral value stored by a material property.
/// </summary>
[StableTypeID("a9af9e77-9a97-5f66-82a0-d720ac5604dc")]
public enum MaterialValueKind
{
    /// <summary>
    /// Scalar floating-point value.
    /// </summary>
    Float,
    /// <summary>
    /// Four-component vector value.
    /// </summary>
    Vector,
    /// <summary>
    /// Linear color value.
    /// </summary>
    Color,
    /// <summary>
    /// Four-by-four matrix value.
    /// </summary>
    Matrix,
    /// <summary>
    /// Texture asset reference.
    /// </summary>
    Texture
}
