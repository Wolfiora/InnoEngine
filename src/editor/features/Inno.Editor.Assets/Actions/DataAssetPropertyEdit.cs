using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Requests one property replacement in an open native data asset.
/// </summary>
public sealed class DataAssetPropertyEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent source identity.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the draft revision on which the edit is based.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; }

    /// <summary>
    /// Gets or sets the serialized property key.
    /// </summary>
    [SerializableProperty]
    public string property { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the neutral property value.
    /// </summary>
    [SerializableProperty]
    public string json { get; set; } = string.Empty;
}
