using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Describes a bounded <c>runtime/run-until</c> request that steps the target's world until one of its properties
/// satisfies a comparison.
/// </summary>
public sealed class EditorRunUntil : ISerializable
{
    /// <summary>
    /// Gets or sets the serialized property of the target, as reported by <c>scene/properties</c>,
    /// optionally followed by dot-separated members of its JSON value, such as <c>localPosition.y</c>.
    /// </summary>
    [SerializableProperty]
    public string property { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how the property value is compared with <see cref="value"/>.
    /// </summary>
    [SerializableProperty]
    public EditorRunUntilComparison comparison { get; set; }

    /// <summary>
    /// Gets or sets the expected value as JSON in the encoding reported by <c>scene/properties</c>.
    /// </summary>
    [SerializableProperty]
    public string value { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the largest number of frames to simulate, from 1 to <see cref="EditorFrameStep.C_MAX_FRAMES"/>.
    /// </summary>
    [SerializableProperty]
    public int maxFrames { get; set; } = 600;

    /// <summary>
    /// Gets or sets the wall-clock limit in seconds before the request is canceled.
    /// </summary>
    [SerializableProperty]
    public float timeoutSeconds { get; set; } = 30f;
}
