using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Supplies an explicit asset destination and template without depending on browser navigation.
/// </summary>
/// <remarks>
/// The caller owns this mutable value. Action requests and deferred menus copy it through Core Serialization.
/// The destination is source-relative; installed read-only sources are rejected by the Assets owner.
/// </remarks>
public sealed class AssetCreationRequest : ISerializable
{
    /// <summary>
    /// Gets or sets the existing destination directory; empty means the project source root.
    /// </summary>
    [SerializableProperty]
    public string directory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the stable identifier of a discovered asset creation template.
    /// </summary>
    [SerializableProperty]
    public string template { get; set; } = string.Empty;
}
