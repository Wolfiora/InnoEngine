using System;
using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Supplies explicit initial state for a preview/start action targeting an open editing scene.
/// </summary>
/// <remarks>
/// The action captures these values before dispatch. The initializer runs once on the isolated copy before
/// its first simulation tick. Neither a failed initializer nor cancellation publishes a partial preview.
/// </remarks>
public sealed class EditorPreviewStart : ISerializable
{
    /// <summary>
    /// Gets or sets the stable type identity of a parameterless EditorPreviewInitializer, or empty for an unchanged copy.
    /// </summary>
    [SerializableProperty]
    public Guid initializer { get; set; }

    /// <summary>
    /// Gets or sets caller-owned initial state bytes interpreted solely by the selected initializer.
    /// </summary>
    [SerializableProperty]
    public byte[] initialState { get; set; } = [];

    /// <summary>
    /// Gets or sets whether the preview waits for explicit preview/step actions instead of advancing each editor frame.
    /// </summary>
    [SerializableProperty]
    public bool paused { get; set; }

    /// <summary>
    /// Gets or sets the automatic simulation rate in hertz from 1 to 240, or zero to follow the Editor.
    /// </summary>
    /// <remarks>
    /// A slow host coalesces elapsed intervals into one tick. Paused previews advance only on explicit steps.
    /// </remarks>
    [SerializableProperty]
    public int frameRate { get; set; }

    /// <summary>
    /// Gets or sets the seed of the preview session's random stream, or null to draw one from operating system entropy.
    /// </summary>
    [SerializableProperty]
    public int? randomSeed { get; set; }
}
