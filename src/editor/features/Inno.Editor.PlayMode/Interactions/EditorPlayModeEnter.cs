using Inno.Core.Serialization;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Configures one Play Mode entry requested by an action client.
/// </summary>
public sealed class EditorPlayModeEnter : ISerializable
{
    /// <summary>
    /// Gets or sets the seed of the Play session's random stream, or null to draw one from operating system entropy.
    /// </summary>
    [SerializableProperty]
    public int? randomSeed { get; set; }
}
