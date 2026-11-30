using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Shaders;

/// <summary>
/// Inserts a typed reroute into an explicitly identified edge of a versioned Shader document.
/// </summary>
/// <remarks>
/// The action copies parameters, validates on the workspace thread and records one reversible edit.
/// Success returns nodeID and the owning asset reference. Coordinates are graph-space values, independent of presentation.
/// </remarks>
public sealed class ShaderRerouteCreation : ISerializable
{
    /// <summary>
    /// Gets or sets the open document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; } = default;

    /// <summary>
    /// Gets or sets the captured graph revision.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the existing edge to split.
    /// </summary>
    [SerializableProperty]
    public string edgeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the new graph-local node identity.
    /// </summary>
    [SerializableProperty]
    public string nodeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the horizontal graph-space position.
    /// </summary>
    [SerializableProperty]
    public float x { get; set; } = 0;

    /// <summary>
    /// Gets or sets the vertical graph-space position.
    /// </summary>
    [SerializableProperty]
    public float y { get; set; } = 0;
}
