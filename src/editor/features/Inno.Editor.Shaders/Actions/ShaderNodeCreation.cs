using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Shaders;

/// <summary>
/// Describes node creation without canvas selection, mouse position or borrowed graph objects.
/// </summary>
/// <remarks>
/// Requests are copied through Core Serialization. Execution validates the open document, revision and referenced ports.
/// Success returns nodeID in the action result values and the owning asset entry in objects.
/// </remarks>
public sealed class ShaderNodeCreation : ISerializable
{
    /// <summary>
    /// Gets or sets the open Shader document identity.
    /// </summary>
    [SerializableProperty]
    public Guid documentID { get; set; } = default;

    /// <summary>
    /// Gets or sets the opaque graph revision captured before preparing this request.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the new node identifier, unique within the destination graph.
    /// </summary>
    [SerializableProperty]
    public string nodeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the discovered node definition identifier.
    /// </summary>
    [SerializableProperty]
    public string definitionID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the referenced function or reusable graph asset, or empty for an ordinary node.
    /// </summary>
    [SerializableProperty]
    public Guid sourceID { get; set; } = default;

    /// <summary>
    /// Gets or sets the exported function name when creating a source-function node.
    /// </summary>
    [SerializableProperty]
    public string function { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the explicit owning stage node, or empty when this node has no stage.
    /// </summary>
    [SerializableProperty]
    public string stageID { get; set; } = string.Empty;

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

    /// <summary>
    /// Gets or sets the existing output node to connect from, or empty for no connection.
    /// </summary>
    [SerializableProperty]
    public string outputNodeID { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the output port paired with outputNodeID, or empty for no connection.
    /// </summary>
    [SerializableProperty]
    public string outputPortID { get; set; } = string.Empty;
}
