using Inno.Core.Serialization;
using Inno.Editor.Assets;

namespace Inno.Editor.Shaders;

/// <summary>
/// Submits one copied graph candidate with its document, expected revision and user-visible operation name.
/// </summary>
public sealed class ShaderGraphEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the identity, revision and graph bytes prepared from a <see cref="ShaderDraftSnapshot"/>.
    /// </summary>
    [SerializableProperty]
    public AssetDraftAssignment assignment { get; set; }

    /// <summary>
    /// Gets or sets a nonempty History description of at most 256 characters.
    /// </summary>
    [SerializableProperty]
    public string name { get; set; } = string.Empty;
}
