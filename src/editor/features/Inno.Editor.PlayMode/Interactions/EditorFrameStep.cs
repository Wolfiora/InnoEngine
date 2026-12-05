using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Selects how many fixed-delta frames a paused preview or Play session simulates.
/// </summary>
public sealed class EditorFrameStep : ISerializable
{
    /// <summary>
    /// The largest frame count accepted by one step request.
    /// </summary>
    public const int C_MAX_FRAMES = 100_000;

    /// <summary>
    /// Gets or sets the number of frames, from 1 to <see cref="C_MAX_FRAMES"/>.
    /// </summary>
    [SerializableProperty]
    public int frames { get; set; } = 1;
}
