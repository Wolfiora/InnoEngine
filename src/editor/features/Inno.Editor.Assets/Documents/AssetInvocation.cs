using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

internal sealed class AssetInvocation : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent ID of the open asset.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the editor generation returned by assets/commands.
    /// </summary>
    [SerializableProperty]
    public long generation { get; set; }

    /// <summary>
    /// Gets or sets the expected draft revision.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets the command ID declared by this asset editor.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the values in the order returned by assets/commands.
    /// </summary>
    [SerializableProperty]
    public string[] arguments { get; set; } = [];
}
