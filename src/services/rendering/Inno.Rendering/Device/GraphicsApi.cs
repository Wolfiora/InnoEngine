using System;

namespace Inno.Rendering;

/// <summary>
/// Identifies the graphics API family selected by the host without exposing a backend-native enum.
/// Pipelines use this value only for capability-aware choices and target artifact selection;
/// it does not require separate pipeline or shader source implementations.
/// </summary>
public readonly record struct GraphicsApi : IComparable<GraphicsApi>
{
    /// <summary>
    /// Non-rendering backend for validation.
    /// </summary>
    public const string NOOP_ID = "Noop";

    /// <summary>
    /// Direct3D 11 renderer.
    /// </summary>
    public const string DIRECT3D11_ID = "Direct3D11";

    /// <summary>
    /// Direct3D 12 renderer.
    /// </summary>
    public const string DIRECT3D12_ID = "Direct3D12";

    /// <summary>
    /// Apple Metal renderer.
    /// </summary>
    public const string METAL_ID = "Metal";

    /// <summary>
    /// Khronos Vulkan renderer.
    /// </summary>
    public const string VULKAN_ID = "Vulkan";

    /// <summary>
    /// Desktop OpenGL renderer.
    /// </summary>
    public const string OPEN_GL_ID = "OpenGL";

    /// <summary>
    /// OpenGL ES renderer.
    /// </summary>
    public const string OPEN_GLES_ID = "OpenGLES";

    /// <summary>
    /// WebGPU renderer.
    /// </summary>
    public const string WEB_GPU_ID = "WebGPU";

    /// <summary>
    /// Creates an open, stable backend identity without registering a backend implementation.
    /// </summary>
    /// <param name="value">
    /// A portable case-sensitive identifier used in target artifact paths.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identifier is empty or contains nonportable characters.
    /// </exception>
    public GraphicsApi(string value)
    {
        var parser = new GraphicsApiParser();
        if (!parser.IsPortableIdentifier(value))
        {
            throw new ArgumentException(
                "Graphics API IDs must begin with a letter or digit and use only portable letters, numbers, dots, underscores or hyphens.",
                nameof(value)
            );
        }
        this.value = value;
    }

    /// <summary>
    /// Gets the stable backend identity used by target artifacts and provider selection.
    /// </summary>
    public string value { get; }

    /// <summary>
    /// Gets whether this value contains an initialized backend identity.
    /// </summary>
    public bool isValid => !string.IsNullOrEmpty(value);

    /// <summary>
    /// Compares two backend identities using stable ordinal ordering.
    /// </summary>
    /// <param name="other">
    /// The other backend identity.
    /// </param>
    /// <returns>
    /// A negative, zero, or positive value according to ordinal identifier order.
    /// </returns>
    public int CompareTo(GraphicsApi other) => string.Compare(value, other.value, StringComparison.Ordinal);

    /// <summary>
    /// Formats the exact stable backend identity.
    /// </summary>
    /// <returns>
    /// The identity, or an empty string for an uninitialized value.
    /// </returns>
    public override string ToString() => value ?? string.Empty;
}
