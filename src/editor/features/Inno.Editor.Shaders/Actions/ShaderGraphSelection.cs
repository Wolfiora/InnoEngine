using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Shaders;

/// <summary>
/// Identifies a versioned graph selection independently of a canvas.
/// </summary>
/// <remarks>
/// The caller owns this value. Action capture copies it through Core Serialization; execution rejects stale document revisions.
/// References and source bytes do not grant permission to edit read-only assets or another workspace.
/// </remarks>
public sealed class ShaderGraphSelection : ISerializable
{
    /// <summary>
    /// Gets or sets the open document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; } = default;

    /// <summary>
    /// Gets or sets the opaque revision captured with the selection.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the distinct selected node identifiers in caller order.
    /// </summary>
    [SerializableProperty]
    public string[] nodeIDs { get; set; } = [];

    /// <summary>
    /// Gets or sets an explicitly selected edge, or empty.
    /// </summary>
    [SerializableProperty]
    public string edgeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets an explicitly selected visual group, or empty.
    /// </summary>
    [SerializableProperty]
    public string groupID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the explicit destination stage used when duplicating nodes, or empty.
    /// </summary>
    [SerializableProperty]
    public string stageID { get; set; } = string.Empty;
}
